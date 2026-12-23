namespace LightSourceMonitor.Models;

/// <summary>
/// Incident lifecycle and short-window alarm digest options.
/// </summary>
public class AlarmEmailOptions
{
    public int ActivationSamples { get; set; } = 3;
    public int RecoverySamples { get; set; } = 3;
    public int AggregationWindowSeconds { get; set; } = 10;
}
