namespace LightSourceMonitor.Models;

public class SimulationSettings
{
    /// <summary>Stable | SingleSpike | SustainedAlarm | MultiChannelAlarm | Flapping | StabilityNoise | Recovery | RandomNoise。</summary>
    public string Scenario { get; set; } = "Stable";
}
