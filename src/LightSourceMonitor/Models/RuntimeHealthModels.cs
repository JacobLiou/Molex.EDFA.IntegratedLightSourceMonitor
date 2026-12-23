namespace LightSourceMonitor.Models;

public enum RuntimeHealthLevel
{
    Disabled,
    Unknown,
    Normal,
    Warning,
    Critical
}

public enum AcquisitionSourceKind
{
    Pd,
    Wm,
    Wba
}

public enum StorageStreamKind
{
    Pd,
    Wm,
    Wba
}

/// <summary>一次真实采集尝试；Success 表示有有效测量，HasPersistableData 表示随后预期会写库。</summary>
public sealed record AcquisitionSampleResult(
    string SourceKey,
    AcquisitionSourceKind Kind,
    string DeviceSn,
    DateTime Timestamp,
    bool Success,
    int ValidItemCount,
    bool HasPersistableData,
    string? Error = null);

/// <summary>一次真实 SQLite 写入结果，由采集服务在 SaveChanges 成功/失败后发布。</summary>
public sealed record StorageWriteResult(
    StorageStreamKind Stream,
    bool Success,
    string? Error = null);

public sealed class SourceHealthState
{
    public required string SourceKey { get; init; }
    public required AcquisitionSourceKind Kind { get; init; }
    public required string DeviceSn { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public TimeSpan ExpectedInterval { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public int ConsecutiveFailures { get; set; }
    public bool LastAttemptFailed { get; set; }
    public string? LastError { get; set; }
}

public sealed class StorageHealthState
{
    public required StorageStreamKind Stream { get; init; }
    public TimeSpan ExpectedInterval { get; set; }
    public DateTimeOffset? PendingDataSince { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public bool LastAttemptFailed { get; set; }
    public string? LastError { get; set; }
}

public sealed record SourceHealthSnapshot
{
    public string SourceKey { get; init; } = "";
    public AcquisitionSourceKind Kind { get; init; }
    public string DeviceSn { get; init; } = "";
    public RuntimeHealthLevel Level { get; init; }
    public TimeSpan ExpectedInterval { get; init; }
    public TimeSpan SilenceThreshold { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public int ConsecutiveFailures { get; init; }
    public bool IsSilent { get; init; }
    public string? Error { get; init; }
}

public sealed record ComponentHealthSnapshot
{
    public RuntimeHealthLevel Level { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public string? Error { get; init; }
    public string Summary { get; init; } = "";
}

public sealed record EmailDeliverySnapshot
{
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public string? LastError { get; init; }
    public string Operation { get; init; } = "";
    public string LastSkippedReason { get; init; } = "";
    public int ConsecutiveFailures { get; init; }
}

public sealed record TmsSyncSnapshot
{
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public string? LastError { get; init; }
    public string Summary { get; init; } = "";
}

public sealed record RuntimeHealthSnapshot
{
    public DateTimeOffset GeneratedAt { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public RuntimeHealthLevel OverallLevel { get; init; }
    public IReadOnlyList<SourceHealthSnapshot> Sources { get; init; } = [];
    public ComponentHealthSnapshot Storage { get; init; } = new();
    public ComponentHealthSnapshot Email { get; init; } = new();
    public ComponentHealthSnapshot Tms { get; init; } = new();
    public DateTimeOffset? DataTrustedUntil { get; init; }
    public long DatabaseSizeBytes { get; init; }
    public long? FreeDiskBytes { get; init; }
    public int TmsPendingCount { get; init; }
    public DateTimeOffset? OldestTmsPendingAt { get; init; }
    public int AlarmCount24h { get; init; }
    public int CriticalAlarmCount24h { get; init; }
    public bool DailyHealthEnabled { get; init; }
    public int DailyHealthHour { get; init; } = 8;
    public DateTimeOffset? LastDailyHealthSuccessAt { get; init; }

    public TimeSpan Uptime => GeneratedAt - StartedAt;

    public static RuntimeHealthSnapshot Initial(DateTimeOffset startedAt) => new()
    {
        GeneratedAt = startedAt,
        StartedAt = startedAt,
        OverallLevel = RuntimeHealthLevel.Unknown
    };
}
