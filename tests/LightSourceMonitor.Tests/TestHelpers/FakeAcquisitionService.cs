using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;

namespace LightSourceMonitor.Tests.TestHelpers;

public sealed class FakeAcquisitionService : IAcquisitionService
{
    public bool IsRunning { get; set; } = true;
    public bool IsPdConnected { get; set; } = true;
    public IReadOnlyDictionary<string, bool> PdDeviceStates { get; } = new Dictionary<string, bool>();
    public WavelengthTableSnapshot? LastWavelengthTable { get; set; }
    public int SamplingIntervalMs { get; set; } = 5000;
    public int WmSweepEveryN { get; set; } = 20;
    public int WbaSweepEveryN { get; set; } = 1;
    public int DbWriteEveryN { get; set; } = 20;

    public event Action<Dictionary<int, MeasurementRecord>>? DataAcquired;
    public event Action<WavelengthTableSnapshot>? WavelengthTableUpdated;
    public event Action<IReadOnlyDictionary<string, WbaTelemetrySnapshot>>? WbaTelemetryAcquired;
    public event Action<DateTime>? AcquisitionCycleCompleted;
    public event Action<AcquisitionSampleResult>? SourceSampleCompleted;
    public event Action<StorageWriteResult>? StorageWriteCompleted;
    public event Action<bool>? PdConnectionChanged;
    public event Action<IReadOnlyDictionary<string, bool>>? PdDeviceConnectionChanged;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        IsRunning = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        IsRunning = false;
        return Task.CompletedTask;
    }

    public void RaiseData(Dictionary<int, MeasurementRecord> batch) => DataAcquired?.Invoke(batch);
    public void RaiseWavelengthTable(WavelengthTableSnapshot snapshot) => WavelengthTableUpdated?.Invoke(snapshot);
    public void RaiseWba(IReadOnlyDictionary<string, WbaTelemetrySnapshot> batch) => WbaTelemetryAcquired?.Invoke(batch);
    public void RaiseCycle(DateTime timestamp) => AcquisitionCycleCompleted?.Invoke(timestamp);
    public void RaiseSample(AcquisitionSampleResult sample) => SourceSampleCompleted?.Invoke(sample);
    public void RaiseStorageWrite(StorageWriteResult result) => StorageWriteCompleted?.Invoke(result);
    public void RaisePdConnection(bool connected) => PdConnectionChanged?.Invoke(connected);
    public void RaisePdDevices(IReadOnlyDictionary<string, bool> states) => PdDeviceConnectionChanged?.Invoke(states);
}
