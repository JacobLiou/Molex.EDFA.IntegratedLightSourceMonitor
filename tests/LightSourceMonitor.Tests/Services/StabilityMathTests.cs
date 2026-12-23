using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Stability;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class StabilityMathTests
{
    [Fact]
    public void ComputeWindow_CalculatesStdPeakToPeakAndDriftSlope()
    {
        var start = new DateTime(2026, 12, 23, 12, 0, 0);
        var samples = Enumerable.Range(0, 4)
            .Select(index => new StabilitySample(start.AddHours(index), index + 1.0)).ToList();

        var result = StabilityMath.ComputeWindow(samples, spikeFloor: 0.01);

        Assert.Equal(2.5, result.Mean, 6);
        Assert.Equal(1.2909944487, result.StdDev, 6);
        Assert.Equal(3, result.PeakToPeak);
        Assert.Equal(1.0, result.DriftRatePerHour, 6);
        Assert.Equal(0, result.SpikeCount);
    }

    [Fact]
    public void ComputeWindow_UsesMedianAndMadToCountIsolatedSpike()
    {
        var start = new DateTime(2026, 12, 23, 12, 0, 0);
        var samples = new[] { 10.0, 10.0, 10.0, 10.0, 10.0, 20.0 }
            .Select((value, index) => new StabilitySample(start.AddSeconds(index * 5), value)).ToList();

        var result = StabilityMath.ComputeWindow(samples, spikeFloor: 0.1);

        Assert.Equal(1, result.SpikeCount);
    }

    [Fact]
    public void ComputeBaseline_UsesMedianMadRatioAndAbsoluteFloors()
    {
        var records = new[] { 0.01, 0.02, 0.03 }.Select((std, index) => new ChannelStabilityRecord
        {
            StdDev = std,
            DriftRatePerHour = 0.001 + index * 0.001
        }).ToList();
        var options = new StabilityOptions { StdRatioThreshold = 3, PowerNoiseFloorDbm = 0.02, PowerDriftFloorDbmPerHour = 0.005 };

        var baseline = StabilityMath.ComputeBaseline(records, StabilityMetricKind.Power, options);

        Assert.Equal(0.02, baseline.MedianStd, 6);
        Assert.Equal(0.01, baseline.MadStd, 6);
        Assert.Equal(0.06, baseline.NoiseThreshold, 6);
        Assert.Equal(0.006, baseline.DriftThreshold, 6);
    }
}
