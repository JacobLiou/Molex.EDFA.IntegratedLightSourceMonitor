namespace LightSourceMonitor.Models;

public enum MorningInspectionCategory
{
    StabilityDeviation,
    SpecApproach,
    SourceHealth,
    StorageHealth,
    EmailHealth,
    TmsHealth,
    BackupHealth,
    DiskHealth
}

public enum MorningInspectionSeverity
{
    Info,
    Warning,
    Critical
}

public sealed record MorningInspectionItem
{
    public string Id { get; init; } = "";
    public MorningInspectionCategory Category { get; init; }
    public MorningInspectionSeverity Severity { get; init; }
    public string Title { get; init; } = "";
    public string Evidence { get; init; } = "";
    public string Recommendation { get; init; } = "";
    public string DeviceSn { get; init; } = "";
    public int? ChannelId { get; init; }
    public StabilityMetricKind? MetricKind { get; init; }
    public IReadOnlyList<string> Stations { get; init; } = [];
    public double Score { get; init; }
}

public sealed record MorningInspectionReport
{
    public DateTimeOffset GeneratedAt { get; init; }
    public int ChannelCount { get; init; }
    public int SourceCount { get; init; }
    public IReadOnlyList<MorningInspectionItem> Items { get; init; } = [];
}

public class MorningInspectionOptions
{
    public int TopN { get; set; } = 10;
    public double LowDiskGb { get; set; } = 5;
    public double TmsStaleHours { get; set; } = 1;
}
