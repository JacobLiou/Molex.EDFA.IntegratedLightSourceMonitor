using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Stability;

public sealed class ChannelStabilityService : IChannelStabilityService
{
    private sealed class ChannelState
    {
        public required int ChannelId { get; init; }
        public required StabilityMetricKind Kind { get; init; }
        public required string DeviceSn { get; init; }
        public required string ChannelName { get; init; }
        public TimeSpan ExpectedInterval { get; set; }
        public DateTime? WindowStart { get; set; }
        public List<StabilitySample> RawSamples { get; } = new();
        public List<StabilitySample> MinuteSamples { get; } = new();
        public StabilityBaseline? Baseline { get; set; }
        public int BaselineSampleCount { get; set; }
        public DateTimeOffset BaselineLastAttempt { get; set; } = DateTimeOffset.MinValue;
        public ChannelStabilityRecord? LastCompleted { get; set; }
        public ChannelStabilitySnapshot Snapshot { get; set; } = new();
    }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ChannelStabilityService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly StabilityOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<string, ChannelState> _states = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastSnapshotPublish = DateTimeOffset.MinValue;

    public event Action? SnapshotsChanged;

    public ChannelStabilityService(
        IServiceScopeFactory scopeFactory,
        IChannelCatalog channelCatalog,
        IOptions<WavelengthServiceSettings> wmOptions,
        IOptions<StabilityOptions> stabilityOptions,
        ILogger<ChannelStabilityService> logger,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider;
        _options = stabilityOptions.Value;

        foreach (var channel in channelCatalog.GetEnabledChannels())
            AddState(channel.Id, StabilityMetricKind.Power, channel.DeviceSN, channel.ChannelName, TimeSpan.FromSeconds(5));
        var wm = wmOptions.Value;
        foreach (var spec in wm.ChannelSpecs.Where(spec => spec.IsEnabled && spec.SpecWavelengthNm > 0))
        {
            var name = string.IsNullOrWhiteSpace(spec.ChannelName) ? $"WM-CH{spec.ChannelIndex}" : spec.ChannelName.Trim();
            AddState(WmAlarmChannelIds.Encode(spec.ChannelIndex), StabilityMetricKind.Wavelength,
                string.IsNullOrWhiteSpace(wm.QueryDeviceId) ? "WM" : wm.QueryDeviceId, name, TimeSpan.FromSeconds(100));
        }
    }

    private void AddState(int channelId, StabilityMetricKind kind, string deviceSn, string channelName, TimeSpan expectedInterval)
    {
        var state = new ChannelState
        {
            ChannelId = channelId,
            Kind = kind,
            DeviceSn = deviceSn,
            ChannelName = channelName,
            ExpectedInterval = expectedInterval
        };
        state.Snapshot = new ChannelStabilitySnapshot
        {
            ChannelId = channelId,
            MetricKind = kind,
            DeviceSN = deviceSn,
            ChannelName = channelName,
            Status = ChannelStabilityStatus.Learning
        };
        _states[Key(channelId, kind)] = state;
    }

    public IReadOnlyList<ChannelStabilitySnapshot> GetCurrentSnapshots()
    {
        lock (_gate)
            return _states.Values.Select(state => state.Snapshot)
                .OrderBy(snapshot => snapshot.DeviceSN, StringComparer.OrdinalIgnoreCase)
                .ThenBy(snapshot => snapshot.ChannelName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<AlarmAssessment?> ObservePowerAsync(
        MeasurementRecord record,
        LaserChannel channel,
        TimeSpan expectedSampleInterval,
        CancellationToken cancellationToken = default)
    {
        var key = Key(channel.Id, StabilityMetricKind.Power);
        lock (_gate)
        {
            if (!_states.ContainsKey(key))
                AddState(channel.Id, StabilityMetricKind.Power, channel.DeviceSN, channel.ChannelName, expectedSampleInterval);
        }
        return await ObserveAsync(key, record.Timestamp, record.Power, expectedSampleInterval, cancellationToken);
    }

    public Task<AlarmAssessment?> ObserveWavelengthAsync(
        DateTime timestamp,
        int wmChannelIndex,
        double wavelengthNm,
        WavelengthServiceChannelSpec spec,
        string queryDeviceId,
        TimeSpan expectedSampleInterval,
        CancellationToken cancellationToken = default)
    {
        var channelId = WmAlarmChannelIds.Encode(wmChannelIndex);
        var deviceSn = string.IsNullOrWhiteSpace(queryDeviceId) ? "WM" : queryDeviceId.Trim();
        var name = string.IsNullOrWhiteSpace(spec.ChannelName) ? $"WM-CH{wmChannelIndex}" : spec.ChannelName.Trim();
        var key = Key(channelId, StabilityMetricKind.Wavelength);
        lock (_gate)
        {
            if (!_states.ContainsKey(key))
                AddState(channelId, StabilityMetricKind.Wavelength, deviceSn, name, expectedSampleInterval);
        }
        return ObserveAsync(key, timestamp, wavelengthNm, expectedSampleInterval, cancellationToken);
    }

    private async Task<AlarmAssessment?> ObserveAsync(
        string key,
        DateTime timestamp,
        double value,
        TimeSpan expectedSampleInterval,
        CancellationToken cancellationToken)
    {
        ChannelState state;
        ChannelStabilityRecord? completed;
        lock (_gate)
        {
            state = _states[key];
            state.ExpectedInterval = expectedSampleInterval > TimeSpan.Zero ? expectedSampleInterval : state.ExpectedInterval;
            completed = AddSample(state, timestamp, value);
            state.Snapshot = BuildSnapshot(state);
        }
        PublishSnapshotsChanged();

        if (completed == null)
            return null;

        await PersistCompletedWindowAsync(completed, cancellationToken);
        await RefreshBaselineIfNeededAsync(state, completed.Timestamp, cancellationToken);
        AlarmAssessment? assessment;
        lock (_gate)
        {
            assessment = BuildAssessment(state, completed);
            state.Snapshot = BuildSnapshot(state);
        }
        PublishSnapshotsChanged();
        return assessment;
    }

    private ChannelStabilityRecord? AddSample(ChannelState state, DateTime timestamp, double value)
    {
        var windowStart = FloorMinute(timestamp);
        if (state.WindowStart.HasValue && windowStart < state.WindowStart.Value)
            return null;

        ChannelStabilityRecord? completed = null;
        if (!state.WindowStart.HasValue)
            state.WindowStart = windowStart;
        if (windowStart > state.WindowStart.Value)
        {
            completed = CompleteWindow(state);
            state.MinuteSamples.Clear();
            state.WindowStart = windowStart;
        }

        state.MinuteSamples.Add(new StabilitySample(timestamp, value));
        state.RawSamples.Add(new StabilitySample(timestamp, value));
        state.RawSamples.RemoveAll(sample => sample.Timestamp < timestamp.AddHours(-1));
        return completed;
    }

    private static DateTime FloorMinute(DateTime timestamp) =>
        new(timestamp.Year, timestamp.Month, timestamp.Day, timestamp.Hour, timestamp.Minute, 0, timestamp.Kind);

    private ChannelStabilityRecord? CompleteWindow(ChannelState state)
    {
        if (state.MinuteSamples.Count == 0)
            return null;
        var expected = Math.Max(1, (int)Math.Round(60 / state.ExpectedInterval.TotalSeconds));
        var statistics = StabilityMath.ComputeWindow(state.MinuteSamples, NoiseFloor(state.Kind));
        var record = new ChannelStabilityRecord
        {
            ChannelId = state.ChannelId,
            MetricKind = state.Kind,
            DeviceSN = state.DeviceSn,
            ChannelName = state.ChannelName,
            Timestamp = state.WindowStart!.Value,
            ExpectedSampleCount = expected,
            ValidSampleCount = statistics.ValidSampleCount,
            DataCompleteness = Math.Min(1, (double)statistics.ValidSampleCount / expected),
            Mean = statistics.Mean,
            StdDev = statistics.StdDev,
            Min = statistics.Min,
            Max = statistics.Max,
            PeakToPeak = statistics.PeakToPeak,
            DriftRatePerHour = statistics.DriftRatePerHour,
            SpikeCount = statistics.SpikeCount
        };
        state.LastCompleted = record;
        return record;
    }

    private async Task PersistCompletedWindowAsync(ChannelStabilityRecord record, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            db.ChannelStabilityRecords.Add(record);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist channel stability window {ChannelId} {Timestamp:O}",
                record.ChannelId, record.Timestamp);
        }
    }

    private async Task RefreshBaselineIfNeededAsync(ChannelState state, DateTime windowStart, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetLocalNow();
        var refreshInterval = state.BaselineSampleCount < _options.MinBaselineWindows
            ? TimeSpan.FromMinutes(1)
            : TimeSpan.FromMinutes(Math.Max(1, _options.BaselineRefreshMinutes));
        if (now - state.BaselineLastAttempt < refreshInterval)
            return;
        state.BaselineLastAttempt = now;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            var cutoff = windowStart.AddDays(-Math.Max(1, _options.BaselineWindowDays));
            var records = await db.ChannelStabilityRecords.AsNoTracking()
                .Where(record => record.ChannelId == state.ChannelId && record.MetricKind == state.Kind
                    && record.Timestamp < windowStart && record.Timestamp >= cutoff
                    && record.DataCompleteness >= _options.MinDataCompleteness)
                .OrderBy(record => record.Timestamp)
                .ToListAsync(cancellationToken);
            state.BaselineSampleCount = records.Count;
            state.Baseline = records.Count >= _options.MinBaselineWindows
                ? StabilityMath.ComputeBaseline(records, state.Kind, _options)
                : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh stability baseline for channel {ChannelId}", state.ChannelId);
        }
    }

    private AlarmAssessment? BuildAssessment(ChannelState state, ChannelStabilityRecord completed)
    {
        if (completed.DataCompleteness < _options.MinDataCompleteness
            || state.Baseline == null
            || state.BaselineSampleCount < _options.MinBaselineWindows)
            return null;

        var baseline = state.Baseline;
        var noiseDegraded = completed.StdDev > baseline.NoiseThreshold;
        var driftDegraded = Math.Abs(completed.DriftRatePerHour) > baseline.DriftThreshold;
        var degraded = noiseDegraded || driftDegraded;
        var measured = noiseDegraded ? completed.StdDev : Math.Abs(completed.DriftRatePerHour);
        var threshold = noiseDegraded ? baseline.NoiseThreshold : baseline.DriftThreshold;
        return new AlarmAssessment
        {
            ChannelId = completed.ChannelId,
            OccurredAt = completed.Timestamp,
            DeviceSn = completed.DeviceSN,
            ChannelName = completed.ChannelName,
            ViolationType = degraded ? AlarmType.StabilityDegraded : null,
            Level = AlarmLevel.Warning,
            MeasuredValue = measured,
            SpecValue = threshold,
            Delta = degraded ? measured - threshold : 0
        };
    }

    private ChannelStabilitySnapshot BuildSnapshot(ChannelState state)
    {
        var latest = state.RawSamples.Count > 0 ? state.RawSamples[^1].Timestamp : (DateTime?)null;
        var samples15m = state.RawSamples.Where(sample => latest.HasValue && sample.Timestamp >= latest.Value.AddMinutes(-15)).ToList();
        var samples1h = state.RawSamples;
        var stats15m = StabilityMath.ComputeWindow(samples15m, NoiseFloor(state.Kind));
        var stats1h = StabilityMath.ComputeWindow(samples1h, NoiseFloor(state.Kind));
        var expected1h = Math.Max(1, (int)Math.Round(3600 / state.ExpectedInterval.TotalSeconds));
        var completeness = Math.Min(1, (double)stats1h.ValidSampleCount / expected1h);
        var baseline = state.Baseline;
        var completed = state.LastCompleted;
        var status = completed == null || stats15m.ValidSampleCount < 2
            ? ChannelStabilityStatus.Learning
            : completed.DataCompleteness < _options.MinDataCompleteness
                ? ChannelStabilityStatus.Insufficient
                : baseline == null
                    ? ChannelStabilityStatus.Learning
                    : completed.StdDev > baseline.NoiseThreshold
                        || Math.Abs(completed.DriftRatePerHour) > baseline.DriftThreshold
                        ? ChannelStabilityStatus.Degraded
                        : ChannelStabilityStatus.Normal;

        return new ChannelStabilitySnapshot
        {
            ChannelId = state.ChannelId,
            MetricKind = state.Kind,
            DeviceSN = state.DeviceSn,
            ChannelName = state.ChannelName,
            Status = status,
            LatestSampleAt = latest,
            StdDev15m = stats15m.ValidSampleCount > 1 ? stats15m.StdDev : null,
            StdDev1h = stats1h.ValidSampleCount > 1 ? stats1h.StdDev : null,
            PeakToPeak1h = stats1h.ValidSampleCount > 1 ? stats1h.PeakToPeak : null,
            DriftRate1h = stats1h.ValidSampleCount > 1 ? stats1h.DriftRatePerHour : null,
            SpikeCount1h = stats1h.SpikeCount,
            DataCompleteness1h = completeness,
            CurrentWindowStd = completed?.StdDev,
            BaselineRatio = baseline != null && completed != null
                ? completed.StdDev / Math.Max(baseline.MedianStd, NoiseFloor(state.Kind))
                : null,
            BaselineSampleCount = state.BaselineSampleCount,
            BaselineNoiseThreshold = baseline?.NoiseThreshold
        };
    }

    private void PublishSnapshotsChanged()
    {
        var now = _timeProvider.GetLocalNow();
        if (now - _lastSnapshotPublish < TimeSpan.FromSeconds(5)) return;
        _lastSnapshotPublish = now;
        SnapshotsChanged?.Invoke();
    }

    public async Task<IReadOnlyList<ChannelStabilityRecord>> GetHistoryAsync(
        int channelId,
        StabilityMetricKind kind,
        DateTime from,
        DateTime to,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
        return await db.ChannelStabilityRecords.AsNoTracking()
            .Where(record => record.ChannelId == channelId && record.MetricKind == kind
                && record.Timestamp >= from && record.Timestamp <= to)
            .OrderBy(record => record.Timestamp)
            .Take(50_000)
            .ToListAsync(cancellationToken);
    }

    private double NoiseFloor(StabilityMetricKind kind) => kind == StabilityMetricKind.Power
        ? _options.PowerNoiseFloorDbm
        : _options.WavelengthNoiseFloorNm;

    private static string Key(int channelId, StabilityMetricKind kind) => $"{kind}:{channelId}";
}
