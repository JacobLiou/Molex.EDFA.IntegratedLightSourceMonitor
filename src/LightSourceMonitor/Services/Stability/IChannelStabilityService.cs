using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;

namespace LightSourceMonitor.Services.Stability;

public interface IChannelStabilityService
{
    event Action? SnapshotsChanged;
    IReadOnlyList<ChannelStabilitySnapshot> GetCurrentSnapshots();
    Task<AlarmAssessment?> ObservePowerAsync(
        MeasurementRecord record,
        LaserChannel channel,
        TimeSpan expectedSampleInterval,
        CancellationToken cancellationToken = default);
    Task<AlarmAssessment?> ObserveWavelengthAsync(
        DateTime timestamp,
        int wmChannelIndex,
        double wavelengthNm,
        WavelengthServiceChannelSpec spec,
        string queryDeviceId,
        TimeSpan expectedSampleInterval,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChannelStabilityRecord>> GetHistoryAsync(
        int channelId,
        StabilityMetricKind kind,
        DateTime from,
        DateTime to,
        CancellationToken cancellationToken = default);
}
