using System.ComponentModel.DataAnnotations;

namespace LightSourceMonitor.Models;

public enum StabilityMetricKind
{
    Power,
    Wavelength
}

public enum ChannelStabilityStatus
{
    Learning,
    Normal,
    Degraded,
    Insufficient
}

public class ChannelStabilityRecord : ITimestampedMeasurement
{
    [Key]
    public long Id { get; set; }
    public int ChannelId { get; set; }
    public StabilityMetricKind MetricKind { get; set; }
    public string DeviceSN { get; set; } = "";
    public string ChannelName { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public int ExpectedSampleCount { get; set; }
    public int ValidSampleCount { get; set; }
    public double DataCompleteness { get; set; }
    public double Mean { get; set; }
    public double StdDev { get; set; }
    public double Min { get; set; }
    public double Max { get; set; }
    public double PeakToPeak { get; set; }
    public double DriftRatePerHour { get; set; }
    public int SpikeCount { get; set; }
}

public sealed record StabilitySample(DateTime Timestamp, double Value);

public sealed record StabilityWindowStatistics
{
    public int ValidSampleCount { get; init; }
    public double Mean { get; init; }
    public double StdDev { get; init; }
    public double Min { get; init; }
    public double Max { get; init; }
    public double PeakToPeak { get; init; }
    public double DriftRatePerHour { get; init; }
    public int SpikeCount { get; init; }
}

public sealed record StabilityBaseline
{
    public int SampleCount { get; init; }
    public double MedianStd { get; init; }
    public double MadStd { get; init; }
    public double MedianAbsoluteDrift { get; init; }
    public double MadAbsoluteDrift { get; init; }
    public double NoiseThreshold { get; init; }
    public double DriftThreshold { get; init; }
}

public sealed record ChannelStabilitySnapshot
{
    public int ChannelId { get; init; }
    public StabilityMetricKind MetricKind { get; init; }
    public string DeviceSN { get; init; } = "";
    public string ChannelName { get; init; } = "";
    public ChannelStabilityStatus Status { get; init; }
    public DateTime? LatestSampleAt { get; init; }
    public double? StdDev15m { get; init; }
    public double? StdDev1h { get; init; }
    public double? PeakToPeak1h { get; init; }
    public double? DriftRate1h { get; init; }
    public int SpikeCount1h { get; init; }
    public double DataCompleteness1h { get; init; }
    public double? CurrentWindowStd { get; init; }
    public double? BaselineRatio { get; init; }
    public int BaselineSampleCount { get; init; }
    public double? BaselineNoiseThreshold { get; init; }
}

public class StabilityOptions
{
    public int BaselineWindowDays { get; set; } = 7;
    public int MinBaselineWindows { get; set; } = 60;
    public double StdRatioThreshold { get; set; } = 3.0;
    public double PowerNoiseFloorDbm { get; set; } = 0.02;
    public double WavelengthNoiseFloorNm { get; set; } = 0.005;
    public double PowerDriftFloorDbmPerHour { get; set; } = 0.02;
    public double WavelengthDriftFloorNmPerHour { get; set; } = 0.005;
    public double MinDataCompleteness { get; set; } = 0.8;
    public int BaselineRefreshMinutes { get; set; } = 15;
}
