using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Stability;

public static class StabilityMath
{
    public static StabilityWindowStatistics ComputeWindow(
        IReadOnlyList<StabilitySample> samples,
        double spikeFloor)
    {
        if (samples.Count == 0)
            return new StabilityWindowStatistics();
        var values = samples.Select(sample => sample.Value).ToArray();
        var mean = values.Average();
        var std = values.Length > 1
            ? Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) / (values.Length - 1))
            : 0;
        var median = Median(values);
        var mad = Median(values.Select(value => Math.Abs(value - median)).ToArray());
        var spikeThreshold = Math.Max(6 * mad, spikeFloor);
        var spikes = values.Count(value => Math.Abs(value - median) > spikeThreshold);

        return new StabilityWindowStatistics
        {
            ValidSampleCount = values.Length,
            Mean = mean,
            StdDev = std,
            Min = values.Min(),
            Max = values.Max(),
            PeakToPeak = values.Max() - values.Min(),
            DriftRatePerHour = ComputeDriftRate(samples),
            SpikeCount = spikes
        };
    }

    public static StabilityBaseline ComputeBaseline(
        IReadOnlyCollection<ChannelStabilityRecord> records,
        StabilityMetricKind kind,
        StabilityOptions options)
    {
        var stdValues = records.Select(record => record.StdDev).ToArray();
        var driftValues = records.Select(record => Math.Abs(record.DriftRatePerHour)).ToArray();
        var medianStd = Median(stdValues);
        var madStd = Median(stdValues.Select(value => Math.Abs(value - medianStd)).ToArray());
        var medianDrift = Median(driftValues);
        var madDrift = Median(driftValues.Select(value => Math.Abs(value - medianDrift)).ToArray());
        var noiseFloor = kind == StabilityMetricKind.Power ? options.PowerNoiseFloorDbm : options.WavelengthNoiseFloorNm;
        var driftFloor = kind == StabilityMetricKind.Power
            ? options.PowerDriftFloorDbmPerHour
            : options.WavelengthDriftFloorNmPerHour;

        return new StabilityBaseline
        {
            SampleCount = records.Count,
            MedianStd = medianStd,
            MadStd = madStd,
            MedianAbsoluteDrift = medianDrift,
            MadAbsoluteDrift = madDrift,
            NoiseThreshold = Math.Max(
                Math.Max(medianStd * options.StdRatioThreshold, medianStd + 3 * madStd), noiseFloor),
            DriftThreshold = Math.Max(
                Math.Max(medianDrift * options.StdRatioThreshold, medianDrift + 3 * madDrift), driftFloor)
        };
    }

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var ordered = values.OrderBy(value => value).ToArray();
        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2
            : ordered[middle];
    }

    private static double ComputeDriftRate(IReadOnlyList<StabilitySample> samples)
    {
        if (samples.Count < 2) return 0;
        var firstTimestamp = samples[0].Timestamp;
        var x = samples.Select(sample => (sample.Timestamp - firstTimestamp).TotalHours).ToArray();
        var y = samples.Select(sample => sample.Value).ToArray();
        var xMean = x.Average();
        var yMean = y.Average();
        var numerator = 0.0;
        var denominator = 0.0;
        for (var i = 0; i < x.Length; i++)
        {
            numerator += (x[i] - xMean) * (y[i] - yMean);
            denominator += (x[i] - xMean) * (x[i] - xMean);
        }
        return denominator > 1e-12 ? numerator / denominator : 0;
    }
}
