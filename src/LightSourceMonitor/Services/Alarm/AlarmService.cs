using System.Collections.Concurrent;
using LightSourceMonitor.Data;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Email;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Alarm;

public class AlarmService : IAlarmService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<AlarmService> _logger;
    private readonly IEmailService _emailService;
    private readonly AlarmEmailOptions _emailOptions;
    private readonly AlarmIncidentLifecycle _lifecycle;
    private readonly AlarmIncidentLifecycle _stabilityLifecycle;
    private readonly SemaphoreSlim _emailSendGate = new(1, 1);
    private readonly object _digestLock = new();
    private readonly Dictionary<string, PendingDigest> _pendingDigests = new(StringComparer.OrdinalIgnoreCase);
    private Task? _digestFlushTask;
    private long _digestSequence;

    private enum LiveZone
    {
        Normal,
        Approach,
        Violation
    }

    private sealed record ChannelLiveState(LiveZone Zone, AlarmLevel Level, DateTime UpdatedAt);

    private sealed class PendingDigest
    {
        public required string DeviceSn { get; init; }
        public required AlarmType AlarmType { get; init; }
        public required AlarmNotificationPhase Phase { get; init; }
        public AlarmLevel Level { get; set; }
        public DateTime OccurredAt { get; set; }
        public DateTime DueAtUtc { get; init; }
        public long Sequence { get; init; }
        public Dictionary<int, AlarmDigestChannel> Items { get; } = new();
    }

    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<int, ChannelLiveState> _pdLiveStates = new();
    private readonly ConcurrentDictionary<int, ChannelLiveState> _wmLiveStates = new();
    private readonly object _statusLock = new();
    private GlobalAlarmSnapshot _currentStatus = new(GlobalAlarmLevel.Normal, 0, 0, 0);

    public event Action<AlarmEvent>? AlarmRaised;
    public event Action<GlobalAlarmSnapshot>? GlobalStatusChanged;

    public GlobalAlarmSnapshot CurrentStatus
    {
        get { lock (_statusLock) return _currentStatus; }
    }

    public TimeSpan LiveStateStaleAfter => StaleAfter;

    public IReadOnlyDictionary<int, ChannelLiveStateSnapshot> GetLiveChannelStates()
    {
        lock (_statusLock)
        {
            var result = new Dictionary<int, ChannelLiveStateSnapshot>(_pdLiveStates.Count + _wmLiveStates.Count);
            foreach (var (channelId, state) in _pdLiveStates)
                result[channelId] = new ChannelLiveStateSnapshot((LiveChannelZone)state.Zone, state.Level, state.UpdatedAt);
            foreach (var (wmChannelIndex, state) in _wmLiveStates)
                result[WmAlarmChannelIds.Encode(wmChannelIndex)] = new ChannelLiveStateSnapshot((LiveChannelZone)state.Zone, state.Level, state.UpdatedAt);
            return result;
        }
    }

    public AlarmService(
        IServiceProvider services,
        ILogger<AlarmService> logger,
        IEmailService emailService,
        IOptions<AlarmEmailOptions> emailOptions)
    {
        _services = services;
        _logger = logger;
        _emailService = emailService;
        _emailOptions = emailOptions.Value;
        _lifecycle = new AlarmIncidentLifecycle(_emailOptions.ActivationSamples, _emailOptions.RecoverySamples);
        _stabilityLifecycle = new AlarmIncidentLifecycle(_emailOptions.ActivationSamples, _emailOptions.RecoverySamples);
    }

    public Task EvaluateStabilityAsync(AlarmAssessment assessment) => ProcessAssessmentAsync(assessment, _stabilityLifecycle);

    public async Task EvaluateAsync(MeasurementRecord record, LaserChannel channel)
    {
        var powerDelta = Math.Abs(record.Power - (channel.SpecPowerMin + channel.SpecPowerMax) / 2.0);
        var wlDelta = channel.SpecWavelength > 0
            ? Math.Abs(record.Wavelength - channel.SpecWavelength)
            : 0;

        UpdatePdLiveState(channel.Id, powerDelta, channel.AlarmDelta, wlDelta);

        var assessment = new AlarmAssessment
        {
            ChannelId = channel.Id,
            OccurredAt = record.Timestamp,
            DeviceSn = channel.DeviceSN,
            ChannelName = channel.ChannelName,
            SpecMin = channel.SpecPowerMin,
            SpecMax = channel.SpecPowerMax
        };
        if (powerDelta > channel.AlarmDelta && channel.AlarmDelta > 0)
        {
            assessment = assessment with
            {
                ViolationType = AlarmType.PowerDrift,
                Level = powerDelta > channel.AlarmDelta * 1.5 ? AlarmLevel.Critical : AlarmLevel.Warning,
                MeasuredValue = record.Power,
                SpecValue = (channel.SpecPowerMin + channel.SpecPowerMax) / 2.0,
                Delta = powerDelta
            };
        }
        else if (wlDelta > 0.05 && channel.SpecWavelength > 0)
        {
            assessment = assessment with
            {
                ViolationType = AlarmType.WavelengthDrift,
                Level = wlDelta > 0.1 ? AlarmLevel.Critical : AlarmLevel.Warning,
                MeasuredValue = record.Wavelength,
                SpecValue = channel.SpecWavelength,
                Delta = wlDelta
            };
        }

        await ProcessAssessmentAsync(assessment);
    }

    public async Task EvaluateWavelengthServiceChannelAsync(
        DateTime occurredAt,
        int wmChannelIndex,
        double measuredWavelengthNm,
        WavelengthServiceChannelSpec spec,
        WavelengthServiceSettings wmSettings,
        string queryDeviceId)
    {
        if (!spec.IsEnabled || spec.SpecWavelengthNm <= 0)
            return;

        var alarmDeltaNm = wmSettings.GetEffectiveAlarmDeltaNm(spec);
        if (alarmDeltaNm <= 0)
            return;

        var wlDelta = Math.Abs(measuredWavelengthNm - spec.SpecWavelengthNm);
        UpdateWmLiveState(wmChannelIndex, wlDelta, alarmDeltaNm);

        var channelLabel = string.IsNullOrWhiteSpace(spec.ChannelName)
            ? Services.Localization.L10n.GetFormat("Common.ChannelIndex", wmChannelIndex)
            : spec.ChannelName.Trim();
        var assessment = new AlarmAssessment
        {
            ChannelId = WmAlarmChannelIds.Encode(wmChannelIndex),
            OccurredAt = occurredAt,
            DeviceSn = string.IsNullOrWhiteSpace(queryDeviceId) ? "WM" : queryDeviceId.Trim(),
            ChannelName = channelLabel,
            SpecValue = spec.SpecWavelengthNm,
            Delta = wlDelta,
            MeasuredValue = measuredWavelengthNm
        };
        if (wlDelta > alarmDeltaNm)
        {
            assessment = assessment with
            {
                ViolationType = AlarmType.WavelengthDrift,
                Level = wlDelta > alarmDeltaNm * 2 ? AlarmLevel.Critical : AlarmLevel.Warning
            };
        }

        await ProcessAssessmentAsync(assessment);
    }

    private async Task ProcessAssessmentAsync(AlarmAssessment assessment, AlarmIncidentLifecycle? lifecycle = null)
    {
        foreach (var action in (lifecycle ?? _lifecycle).Evaluate(assessment))
        {
            switch (action.Kind)
            {
                case AlarmIncidentActionKind.Started:
                    if (!await SaveNewAlarmAsync(action.Incident)) continue;
                    AlarmRaised.SafeInvoke(action.Incident, nameof(AlarmRaised));
                    QueueNotification(action, AlarmNotificationPhase.Started);
                    _logger.LogWarning("Alarm started: {Type} on {Channel} — level={Level}, peak={Delta:F3}",
                        action.Incident.AlarmType, assessment.ChannelName, action.Incident.Level, action.Incident.Delta);
                    break;
                case AlarmIncidentActionKind.Escalated:
                    action.Incident.EscalatedAt ??= assessment.OccurredAt;
                    if (!await SaveAlarmUpdateAsync(action.Incident, "escalation")) continue;
                    QueueNotification(action, AlarmNotificationPhase.Escalated);
                    _logger.LogWarning("Alarm escalated: channelId={ChannelId}, type={Type}, peak={Delta:F3}",
                        action.Incident.ChannelId, action.Incident.AlarmType, action.Incident.Delta);
                    break;
                case AlarmIncidentActionKind.Recovered:
                    if (!await SaveAlarmUpdateAsync(action.Incident, "recovery")) continue;
                    QueueNotification(action, AlarmNotificationPhase.Recovered);
                    _logger.LogInformation("Alarm recovered: channelId={ChannelId}, type={Type}, occurredAt={OccurredAt:O}, resolvedAt={ResolvedAt:O}",
                        action.Incident.ChannelId, action.Incident.AlarmType, action.Incident.OccurredAt, action.Incident.ResolvedAt);
                    break;
            }
        }
    }

    private async Task<bool> SaveNewAlarmAsync(AlarmEvent alarm)
    {
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            db.AlarmEvents.Add(alarm);
            await db.SaveChangesAsync();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save new alarm event; notification suppressed");
            return false;
        }
    }

    private async Task<bool> SaveAlarmUpdateAsync(AlarmEvent alarm, string stage)
    {
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            db.AlarmEvents.Update(alarm);
            await db.SaveChangesAsync();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save alarm {Stage}; notification suppressed", stage);
            return false;
        }
    }

    private void QueueNotification(AlarmIncidentAction action, AlarmNotificationPhase phase)
    {
        var assessment = action.Assessment;
        var deviceSn = string.IsNullOrWhiteSpace(assessment.DeviceSn) ? "UNKNOWN_SN" : assessment.DeviceSn.Trim();
        var key = $"{deviceSn}_{action.Incident.AlarmType}_{phase}";
        lock (_digestLock)
        {
            if (_pendingDigests.TryGetValue(key, out var existing)
                && existing.Items.TryGetValue(action.Incident.ChannelId, out var existingItem)
                && !ReferenceEquals(existingItem.Alarm, action.Incident))
            {
                key = $"{key}_{action.Incident.Id}";
            }

            if (!_pendingDigests.TryGetValue(key, out var pending))
            {
                pending = new PendingDigest
                {
                    DeviceSn = deviceSn,
                    AlarmType = action.Incident.AlarmType,
                    Phase = phase,
                    Level = action.Incident.Level,
                    OccurredAt = phase == AlarmNotificationPhase.Recovered
                        ? assessment.OccurredAt
                        : action.Incident.OccurredAt,
                    DueAtUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(_emailOptions.AggregationWindowSeconds, 0, 60)),
                    Sequence = ++_digestSequence
                };
                _pendingDigests[key] = pending;
            }
            pending.Level = (AlarmLevel)Math.Max((int)pending.Level, (int)action.Incident.Level);
            pending.Items[action.Incident.ChannelId] = new AlarmDigestChannel
            {
                Alarm = action.Incident,
                ChannelName = assessment.ChannelName,
                SpecMin = assessment.SpecMin,
                SpecMax = assessment.SpecMax
            };

            if (_digestFlushTask?.IsCompleted != false)
            {
                _digestFlushTask = FlushPendingDigestsAsync();
                _digestFlushTask.SafeFireAndForget("AlarmService.FlushPendingDigests");
            }
        }
    }

    private async Task FlushPendingDigestsAsync()
    {
        while (true)
        {
            PendingDigest? next;
            lock (_digestLock)
            {
                next = _pendingDigests.Values.OrderBy(digest => digest.DueAtUtc).ThenBy(digest => digest.Sequence).FirstOrDefault();
                if (next == null)
                {
                    _digestFlushTask = null;
                    return;
                }
            }

            var delay = next.DueAtUtc - DateTime.UtcNow;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay);

            List<PendingDigest> ready;
            lock (_digestLock)
            {
                var now = DateTime.UtcNow;
                ready = _pendingDigests.Where(kvp => kvp.Value.DueAtUtc <= now)
                    .OrderBy(kvp => kvp.Value.Sequence)
                    .Select(kvp => kvp.Value)
                    .ToList();
                foreach (var key in _pendingDigests.Where(kvp => kvp.Value.DueAtUtc <= now).Select(kvp => kvp.Key).ToList())
                    _pendingDigests.Remove(key);
            }

            foreach (var pending in ready)
                await SendDigestAsync(pending);
        }
    }

    private async Task SendDigestAsync(PendingDigest pending)
    {
        var digest = new AlarmDigest
        {
            DeviceSn = pending.DeviceSn,
            AlarmType = pending.AlarmType,
            Phase = pending.Phase,
            Level = pending.Level,
            OccurredAt = pending.OccurredAt,
            Items = pending.Items.Values.OrderBy(item => item.ChannelName, StringComparer.OrdinalIgnoreCase).ToList()
        };

        await _emailSendGate.WaitAsync();
        try
        {
            var sent = await _emailService.SendAlarmDigestAsync(digest);
            if (sent)
            {
                await MarkDigestEmailSentAsync(digest.Items);
                await RecordNotificationResultsAsync(digest, AlarmNotificationStatus.Success, "");
            }
            else
            {
                await RecordNotificationResultsAsync(digest, AlarmNotificationStatus.Skipped,
                    string.IsNullOrWhiteSpace(_emailService.DeliveryStatus.LastSkippedReason)
                        ? "FilteredOrUnconfigured" : _emailService.DeliveryStatus.LastSkippedReason);
            }
        }
        catch (Exception ex)
        {
            await RecordNotificationResultsAsync(digest, AlarmNotificationStatus.Failed, ex.Message);
            _logger.LogWarning(ex, "Failed to send alarm digest: {Device}, {Type}, {Phase}",
                digest.DeviceSn, digest.AlarmType, digest.Phase);
        }
        finally
        {
            _emailSendGate.Release();
        }
    }

    private async Task RecordNotificationResultsAsync(AlarmDigest digest, AlarmNotificationStatus status, string reason)
    {
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            var digestId = Guid.NewGuid().ToString("N");
            foreach (var item in digest.Items)
            {
                db.AlarmNotificationRecords.Add(new AlarmNotificationRecord
                {
                    DigestId = digestId,
                    AlarmEventId = item.Alarm.Id,
                    DeviceSN = digest.DeviceSn,
                    AlarmType = digest.AlarmType,
                    Phase = digest.Phase,
                    OccurredAt = DateTime.Now,
                    Status = status,
                    Reason = reason,
                    ChannelCount = digest.Items.Count
                });
            }
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist alarm notification result {Phase}", digest.Phase);
        }
    }

    private async Task MarkDigestEmailSentAsync(IReadOnlyList<AlarmDigestChannel> items)
    {
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            foreach (var item in items)
            {
                item.Alarm.EmailSent = true;
                db.AlarmEvents.Update(item.Alarm);
            }
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Alarm digest sent but EmailSent persistence failed");
        }
    }

    private static void Classify(double delta, double threshold, ref LiveZone zone, ref AlarmLevel level)
    {
        if (threshold <= 0)
            return;
        if (delta > threshold)
        {
            if (zone != LiveZone.Violation || level == AlarmLevel.Warning)
                level = delta > threshold * 1.5 ? AlarmLevel.Critical : AlarmLevel.Warning;
            zone = LiveZone.Violation;
        }
        else if (delta > threshold * 0.8 && zone != LiveZone.Violation)
        {
            zone = LiveZone.Approach;
        }
    }

    private void UpdatePdLiveState(int channelId, double powerDelta, double alarmDelta, double wlDelta)
    {
        var zone = LiveZone.Normal;
        var level = AlarmLevel.Warning;
        Classify(powerDelta, alarmDelta, ref zone, ref level);
        Classify(wlDelta, 0.05, ref zone, ref level);
        _pdLiveStates[channelId] = new ChannelLiveState(zone, level, DateTime.Now);
        RefreshGlobalStatus();
    }

    private void UpdateWmLiveState(int wmChannelIndex, double wlDelta, double alarmDeltaNm)
    {
        var zone = LiveZone.Normal;
        var level = AlarmLevel.Warning;
        Classify(wlDelta, alarmDeltaNm, ref zone, ref level);
        _wmLiveStates[wmChannelIndex] = new ChannelLiveState(zone, level, DateTime.Now);
        RefreshGlobalStatus();
    }

    private void RefreshGlobalStatus()
    {
        GlobalAlarmSnapshot snapshot;
        GlobalAlarmSnapshot? previous;

        lock (_statusLock)
        {
            var cutoff = DateTime.Now - StaleAfter;
            var critical = 0;
            var warning = 0;
            var approach = 0;

            foreach (var state in _pdLiveStates.Values.Concat(_wmLiveStates.Values))
            {
                if (state.UpdatedAt < cutoff)
                    continue;
                if (state.Zone == LiveZone.Violation)
                {
                    if (state.Level == AlarmLevel.Critical) critical++;
                    else warning++;
                }
                else if (state.Zone == LiveZone.Approach)
                {
                    approach++;
                }
            }

            var level = critical > 0
                ? GlobalAlarmLevel.Alarm
                : (warning + approach > 0 ? GlobalAlarmLevel.Warning : GlobalAlarmLevel.Normal);
            snapshot = new GlobalAlarmSnapshot(level, critical, warning, approach);
            previous = _currentStatus;
            _currentStatus = snapshot;
        }

        if (previous != snapshot)
            GlobalStatusChanged.SafeInvoke(snapshot, nameof(GlobalStatusChanged));
    }
}
