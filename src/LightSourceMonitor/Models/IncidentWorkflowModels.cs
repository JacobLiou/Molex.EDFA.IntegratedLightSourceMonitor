using System.ComponentModel.DataAnnotations;

namespace LightSourceMonitor.Models;

public enum AlarmNotificationStatus
{
    Success,
    Failed,
    Skipped
}

public class AlarmNotificationRecord
{
    [Key]
    public long Id { get; set; }
    public string DigestId { get; set; } = "";
    public long AlarmEventId { get; set; }
    public string DeviceSN { get; set; } = "";
    public AlarmType AlarmType { get; set; }
    public AlarmNotificationPhase Phase { get; set; }
    public DateTime OccurredAt { get; set; }
    public AlarmNotificationStatus Status { get; set; }
    public string Reason { get; set; } = "";
    public int ChannelCount { get; set; }
}

public class MaintenanceConfig
{
    public bool Enabled { get; set; }
    public DateTimeOffset StartAt { get; set; }
    public DateTimeOffset EndAt { get; set; }
    public string Reason { get; set; } = "";
}

public sealed record MaintenanceStatus
{
    public bool IsSuppressed { get; init; }
    public DateTimeOffset StartAt { get; init; }
    public DateTimeOffset EndAt { get; init; }
    public string Reason { get; init; } = "";
    public TimeSpan Remaining { get; init; }
}

public sealed record IncidentTimelineItem(
    DateTime Timestamp,
    string Kind,
    string Title,
    string Details);

public sealed record IncidentDetailModel
{
    public required AlarmEvent Incident { get; init; }
    public string DeviceSn { get; init; } = "";
    public string ChannelName { get; init; } = "";
    public string RackName { get; init; } = "";
    public IReadOnlyList<string> Stations { get; init; } = [];
    public string EnvironmentSummary { get; init; } = "";
    public IReadOnlyList<AlarmEvent> OtherIncidents { get; init; } = [];
    public IReadOnlyList<AlarmNotificationRecord> Notifications { get; init; } = [];
    public IReadOnlyList<IncidentTimelineItem> Timeline { get; init; } = [];
    public TimeSpan Duration { get; init; }
}
