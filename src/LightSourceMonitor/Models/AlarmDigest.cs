namespace LightSourceMonitor.Models;

public enum AlarmNotificationPhase
{
    Started,
    Escalated,
    Recovered
}

public sealed record AlarmDigestChannel
{
    public required AlarmEvent Alarm { get; init; }
    public string ChannelName { get; init; } = "";
    public double? SpecMin { get; init; }
    public double? SpecMax { get; init; }
}

public sealed record AlarmDigest
{
    public string DeviceSn { get; init; } = "";
    public AlarmType AlarmType { get; init; }
    public AlarmNotificationPhase Phase { get; init; }
    public AlarmLevel Level { get; init; }
    public DateTime OccurredAt { get; init; }
    public IReadOnlyList<AlarmDigestChannel> Items { get; init; } = [];
}
