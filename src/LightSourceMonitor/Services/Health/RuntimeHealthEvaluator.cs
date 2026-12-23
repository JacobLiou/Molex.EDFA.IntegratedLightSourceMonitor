using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Health;

public static class RuntimeHealthEvaluator
{
    private static readonly TimeSpan MinimumSilenceThreshold = TimeSpan.FromSeconds(30);
    private const int SilenceMultiplier = 3;

    public static TimeSpan GetSilenceThreshold(TimeSpan expectedInterval)
    {
        var safeInterval = expectedInterval > TimeSpan.Zero ? expectedInterval : MinimumSilenceThreshold;
        var dynamicThreshold = TimeSpan.FromTicks(safeInterval.Ticks * SilenceMultiplier);
        return dynamicThreshold > MinimumSilenceThreshold ? dynamicThreshold : MinimumSilenceThreshold;
    }

    public static SourceHealthSnapshot EvaluateSource(
        SourceHealthState state,
        DateTimeOffset now,
        bool acquisitionRunning)
    {
        var threshold = GetSilenceThreshold(state.ExpectedInterval);
        var freshnessReference = state.LastSuccessAt ?? state.StartedAt;
        var isSilent = acquisitionRunning && now - freshnessReference > threshold;
        var level = !acquisitionRunning || (!isSilent && state.LastSuccessAt == null && !state.LastAttemptFailed)
            ? RuntimeHealthLevel.Unknown
            : isSilent
                ? RuntimeHealthLevel.Critical
                : state.LastAttemptFailed
                    ? RuntimeHealthLevel.Warning
                    : RuntimeHealthLevel.Normal;

        return new SourceHealthSnapshot
        {
            SourceKey = state.SourceKey,
            Kind = state.Kind,
            DeviceSn = state.DeviceSn,
            Level = level,
            ExpectedInterval = state.ExpectedInterval,
            SilenceThreshold = threshold,
            LastAttemptAt = state.LastAttemptAt,
            LastSuccessAt = state.LastSuccessAt,
            ConsecutiveFailures = state.ConsecutiveFailures,
            IsSilent = isSilent,
            Error = state.LastError
        };
    }

    public static ComponentHealthSnapshot EvaluateStorage(
        IEnumerable<StorageHealthState> states,
        IReadOnlySet<StorageStreamKind> enabledStreams,
        DateTimeOffset now)
    {
        var snapshots = states.Select(state => EvaluateStorageStream(state, enabledStreams.Contains(state.Stream), now)).ToList();
        var enabled = snapshots.Where(s => s.Level != RuntimeHealthLevel.Disabled).ToList();
        if (enabled.Count == 0)
            return new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Disabled };

        var level = enabled.Any(s => s.Level == RuntimeHealthLevel.Critical)
            ? RuntimeHealthLevel.Critical
            : enabled.Any(s => s.Level == RuntimeHealthLevel.Unknown)
                ? RuntimeHealthLevel.Unknown
                : RuntimeHealthLevel.Normal;
        var latestError = enabled.FirstOrDefault(s => s.Level == RuntimeHealthLevel.Critical && s.Error != null)
            ?? enabled.FirstOrDefault(s => s.Error != null);

        return new ComponentHealthSnapshot
        {
            Level = level,
            LastAttemptAt = enabled.Select(s => s.LastAttemptAt).Where(t => t.HasValue).Max(),
            LastSuccessAt = enabled.Select(s => s.LastSuccessAt).Where(t => t.HasValue).Max(),
            Error = latestError?.Error
        };
    }

    private static ComponentHealthSnapshot EvaluateStorageStream(
        StorageHealthState state,
        bool enabled,
        DateTimeOffset now)
    {
        if (!enabled)
            return new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Disabled };

        var threshold = GetSilenceThreshold(state.ExpectedInterval);
        var writeFailed = state.LastAttemptFailed;
        var writeSilent = state.PendingDataSince.HasValue && now - state.PendingDataSince.Value > threshold;
        var level = writeFailed || writeSilent
            ? RuntimeHealthLevel.Critical
            : state.LastSuccessAt.HasValue
                ? RuntimeHealthLevel.Normal
                : RuntimeHealthLevel.Unknown;

        return new ComponentHealthSnapshot
        {
            Level = level,
            LastAttemptAt = state.LastAttemptAt,
            LastSuccessAt = state.LastSuccessAt,
            Error = state.LastError
        };
    }

    public static RuntimeHealthLevel CombineOverall(RuntimeHealthSnapshot snapshot)
    {
        if (snapshot.Sources.Any(s => s.Level == RuntimeHealthLevel.Critical)
            || snapshot.Storage.Level == RuntimeHealthLevel.Critical)
            return RuntimeHealthLevel.Critical;

        if (snapshot.Sources.Any(s => s.Level == RuntimeHealthLevel.Warning)
            || snapshot.Storage.Level == RuntimeHealthLevel.Warning
            || snapshot.Email.Level == RuntimeHealthLevel.Warning
            || snapshot.Tms.Level == RuntimeHealthLevel.Warning)
            return RuntimeHealthLevel.Warning;

        if (snapshot.Sources.Any(s => s.Level == RuntimeHealthLevel.Unknown)
            || snapshot.Storage.Level == RuntimeHealthLevel.Unknown)
            return RuntimeHealthLevel.Unknown;

        return RuntimeHealthLevel.Normal;
    }

    public static DateTimeOffset? GetDataTrustedUntil(IEnumerable<SourceHealthSnapshot> sources)
    {
        var enabled = sources.Where(s => s.Level != RuntimeHealthLevel.Disabled).ToList();
        if (enabled.Count == 0 || enabled.Any(s => !s.LastSuccessAt.HasValue))
            return null;

        return enabled.Min(s => s.LastSuccessAt);
    }
}
