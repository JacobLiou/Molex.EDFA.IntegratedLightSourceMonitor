using LightSourceMonitor.Data;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Email;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace LightSourceMonitor.Services.Alarm;

public class AlarmService : IAlarmService
{
    private const double UnifiedAlarmThreshold = 0.15;
    private readonly IServiceProvider _services;
    private readonly ILogger<AlarmService> _logger;
    private readonly IEmailService _emailService;
    private readonly AlarmEmailOptions _emailOptions;
    private readonly ConcurrentDictionary<string, DateTime> _lastEmailSentUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _emailSendGate = new(1, 1);

    // ── 全局塔灯状态（活跃区间追踪）──────────────────────────────
    // 告警事件是"越限瞬间"的一次性记录；塔灯需要的是"当前还在不在限外"的持续状态。
    // 每次评估（每周期每通道）实时刷新区带（正常/接近/超限），停止评估的通道按陈旧忽略。
    private enum LiveZone
    {
        Normal,
        Approach,
        Violation
    }

    private sealed record ChannelLiveState(LiveZone Zone, AlarmLevel Level, DateTime UpdatedAt);

    /// <summary>超此时长未再评估的通道状态视为陈旧（设备/服务静默），不计入塔灯。</summary>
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
    }

    public async Task EvaluateAsync(MeasurementRecord record, LaserChannel channel)
    {
        var powerDelta = Math.Abs(record.Power - (channel.SpecPowerMin + channel.SpecPowerMax) / 2.0);
        var wlDelta = channel.SpecWavelength > 0
            ? Math.Abs(record.Wavelength - channel.SpecWavelength)
            : 0;

        UpdatePdLiveState(channel.Id, powerDelta, channel.AlarmDelta, wlDelta);

        AlarmEvent? alarm = null;

        if (powerDelta > channel.AlarmDelta && channel.AlarmDelta > 0)
        {
            var level = powerDelta > channel.AlarmDelta * 1.5 ? AlarmLevel.Critical : AlarmLevel.Warning;
            alarm = new AlarmEvent
            {
                ChannelId = channel.Id,
                OccurredAt = record.Timestamp,
                AlarmType = AlarmType.PowerDrift,
                Level = level,
                MeasuredValue = record.Power,
                SpecValue = (channel.SpecPowerMin + channel.SpecPowerMax) / 2.0,
                Delta = powerDelta
            };
        }
        else if (wlDelta > 0.05 && channel.SpecWavelength > 0)
        {
            var level = wlDelta > 0.1 ? AlarmLevel.Critical : AlarmLevel.Warning;
            alarm = new AlarmEvent
            {
                ChannelId = channel.Id,
                OccurredAt = record.Timestamp,
                AlarmType = AlarmType.WavelengthDrift,
                Level = level,
                MeasuredValue = record.Wavelength,
                SpecValue = channel.SpecWavelength,
                Delta = wlDelta
            };
        }

        if (alarm == null)
        {
            return;
        }

        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            db.AlarmEvents.Add(alarm);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save alarm event");
        }

        AlarmRaised.SafeInvoke(alarm, nameof(AlarmRaised));
        _logger.LogWarning("Alarm: {Type} on {Channel} — measured={Value:F3}, spec={Spec:F3}, delta={Delta:F3}",
            alarm.AlarmType, channel.ChannelName, alarm.MeasuredValue, alarm.SpecValue, alarm.Delta);

        _ = TrySendEmailAsync(alarm, channel.DeviceSN, channel.ChannelName, channel.SpecPowerMin, channel.SpecPowerMax);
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
        if (wlDelta <= alarmDeltaNm)
            return;

        var level = wlDelta > alarmDeltaNm * 1.5 ? AlarmLevel.Critical : AlarmLevel.Warning;
        var alarm = new AlarmEvent
        {
            ChannelId = WmAlarmChannelIds.Encode(wmChannelIndex),
            OccurredAt = occurredAt,
            AlarmType = AlarmType.WavelengthDrift,
            Level = level,
            MeasuredValue = measuredWavelengthNm,
            SpecValue = spec.SpecWavelengthNm,
            Delta = wlDelta
        };

        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            db.AlarmEvents.Add(alarm);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save WM wavelength alarm event");
        }

        AlarmRaised.SafeInvoke(alarm, nameof(AlarmRaised));
        _logger.LogWarning(
            "WM alarm: WavelengthDrift on index {Index} — measured={Value:F3} nm, spec={Spec:F3} nm, delta={Delta:F3} nm",
            wmChannelIndex, alarm.MeasuredValue, alarm.SpecValue, alarm.Delta);

        var deviceSn = string.IsNullOrWhiteSpace(queryDeviceId) ? "WM" : queryDeviceId.Trim();
        var channelLabel = string.IsNullOrWhiteSpace(spec.ChannelName)
            ? Services.Localization.L10n.GetFormat("Common.ChannelIndex", wmChannelIndex)
            : spec.ChannelName.Trim();
        _ = TrySendEmailAsync(alarm, deviceSn, channelLabel, null, null);
    }

    // ── 全局塔灯状态计算 ─────────────────────────────────────────
    // 区带判定与总览页通道卡片颜色语义一致：>1.0×阈值=超限（红），>0.8×=接近（黄），其余=正常。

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

    private static string EmailThrottleKey(string? deviceSn, string? channelName, int channelId, AlarmType type)
    {
        var sn = string.IsNullOrWhiteSpace(deviceSn) ? "UNKNOWN_SN" : deviceSn.Trim();
        var name = string.IsNullOrWhiteSpace(channelName) ? $"CH{channelId}" : channelName.Trim();
        return $"{sn}_{name}_{type}";
    }

    private TimeSpan GetMinEmailInterval()
    {
        var m = _emailOptions.MinIntervalMinutes;
        if (m < 30) m = 30;
        if (m > 24 * 60) m = 24 * 60;
        return TimeSpan.FromMinutes(m);
    }

    private async Task TrySendEmailAsync(AlarmEvent alarm, string? deviceSn, string? channelName, double? specMin, double? specMax)
    {
        if (!await _emailSendGate.WaitAsync(0))
        {
            _logger.LogDebug("Alarm email skipped: another send task is in progress");
            return;
        }

        var key = EmailThrottleKey(deviceSn, channelName, alarm.ChannelId, alarm.AlarmType);
        var interval = GetMinEmailInterval();
        var nowUtc = DateTime.UtcNow;

        try
        {
            if (_lastEmailSentUtc.TryGetValue(key, out var lastSentUtc) && nowUtc - lastSentUtc < interval)
            {
                _logger.LogDebug(
                    "Alarm email suppressed (debounce): key={Key}, last={Last:O}, interval={Interval}",
                    key, lastSentUtc, interval);
                return;
            }

            // Reserve before await so concurrent background tasks cannot send duplicate mails.
            _lastEmailSentUtc[key] = nowUtc;

            await _emailService.SendAlarmEmailAsync(
                alarm,
                channelName,
                deviceSn,
                UnifiedAlarmThreshold,
                specMin,
                specMax);
            alarm.EmailSent = true;
            _logger.LogInformation(
                "Alarm email sent: channelId={ChannelId}, type={Type}, level={Level}, occurredAt={OccurredAt:O}",
                alarm.ChannelId, alarm.AlarmType, alarm.Level, alarm.OccurredAt);

            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            db.AlarmEvents.Update(alarm);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send alarm email");
            // Keep throttle reservation to avoid hammering a failing API; next window opens after interval.
        }
        finally
        {
            _emailSendGate.Release();
        }
    }
}
