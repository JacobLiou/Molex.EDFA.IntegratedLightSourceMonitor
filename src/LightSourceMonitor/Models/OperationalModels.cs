namespace LightSourceMonitor.Models;

public enum DatabaseBackupState
{
    NotRun,
    Running,
    Success,
    Failed
}

public sealed record DatabaseBackupSnapshot
{
    public DatabaseBackupState State { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public string? LastError { get; init; }
    public string LastBackupFileName { get; init; } = "";
    public long LastBackupSizeBytes { get; init; }
    public int RetainedFileCount { get; init; }
    public int ConsecutiveFailures { get; init; }
}

public sealed record SupportPackageResult
{
    public string PackagePath { get; init; } = "";
    public long SizeBytes { get; init; }
    public int EntryCount { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record BuildInfoSnapshot
{
    public string ProductName { get; init; } = "LightSourceMonitor";
    public string Version { get; init; } = "";
    public string InformationalVersion { get; init; } = "";
    public string Commit { get; init; } = "";
    public DateTimeOffset BuildTimeUtc { get; init; }
    public string Platform { get; init; } = "win-x86";
    public int TopologyConfigVersion { get; init; }
    public string ConfigFingerprint { get; init; } = "";
}
