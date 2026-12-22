using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// 全局塔灯状态（活跃区间追踪）：
/// 每周期评估刷新通道区带（正常/接近/超限），塔灯 = 最差通道状态；
/// 恢复正常后塔灯回绿（事件是一次性的，状态是持续的——这是两者语义差异的回归保障）。
/// 区带阈值与总览页通道卡片一致：&gt;1.0×阈值=超限（红），&gt;0.8×=接近（黄）。
/// </summary>
public class AlarmServiceGlobalStatusTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeEmailService _email = new();
    private readonly AlarmService _service;
    private readonly List<GlobalAlarmSnapshot> _statusChanges = new();

    private static LaserChannel MakeChannel(int id = 1, double specMin = -10.5, double specMax = -9.5,
        double alarmDelta = 0.2, double specWavelength = 1550.0) => new()
    {
        Id = id,
        DeviceSN = "SN-A",
        ChannelIndex = 0,
        ChannelName = "CH1",
        SpecPowerMin = specMin,
        SpecPowerMax = specMax,
        AlarmDelta = alarmDelta,
        SpecWavelength = specWavelength,
        IsEnabled = true
    };

    public AlarmServiceGlobalStatusTests()
    {
        _service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions()));
        _service.GlobalStatusChanged += _statusChanges.Add;
    }

    private Task EvaluateAsync(double power, LaserChannel channel) =>
        _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id,
            Timestamp = new DateTime(2026, 12, 22, 12, 0, 0),
            Power = power,
            Wavelength = channel.SpecWavelength
        }, channel);

    [Fact]
    public async Task AllInSpec_StatusNormal()
    {
        await EvaluateAsync(-10.0, MakeChannel()); // Δ=0

        var status = _service.CurrentStatus;
        Assert.Equal(GlobalAlarmLevel.Normal, status.Level);
        Assert.Equal(0, status.CriticalChannels);
        Assert.Equal(0, status.WarningChannels);
        Assert.Equal(0, status.ApproachChannels);
    }

    [Fact]
    public async Task ApproachZone_Between0_8And1_0_StatusWarning()
    {
        await EvaluateAsync(-10.17, MakeChannel()); // Δ=0.17 ∈ (0.16, 0.2] → 接近区

        var status = _service.CurrentStatus;
        Assert.Equal(GlobalAlarmLevel.Warning, status.Level);
        Assert.Equal(0, status.CriticalChannels + status.WarningChannels);
        Assert.Equal(1, status.ApproachChannels);
    }

    [Fact]
    public async Task WarningLevelViolation_StatusWarning()
    {
        await EvaluateAsync(-10.25, MakeChannel()); // Δ=0.25 ∈ (0.2, 0.3] → Warning 超限

        var status = _service.CurrentStatus;
        Assert.Equal(GlobalAlarmLevel.Warning, status.Level);
        Assert.Equal(1, status.WarningChannels);
        Assert.Equal(0, status.CriticalChannels);
    }

    [Fact]
    public async Task CriticalLevelViolation_StatusAlarm()
    {
        await EvaluateAsync(-10.35, MakeChannel()); // Δ=0.35 > 0.3 → Critical 超限

        var status = _service.CurrentStatus;
        Assert.Equal(GlobalAlarmLevel.Alarm, status.Level);
        Assert.Equal(1, status.CriticalChannels);
    }

    [Fact]
    public async Task Recovery_BackInSpec_ReturnsToNormal()
    {
        var channel = MakeChannel();
        await EvaluateAsync(-10.35, channel); // Critical 超限 → 红
        Assert.Equal(GlobalAlarmLevel.Alarm, _service.CurrentStatus.Level);

        await EvaluateAsync(-10.0, channel); // 恢复 → 绿

        Assert.Equal(GlobalAlarmLevel.Normal, _service.CurrentStatus.Level);
        Assert.Equal(0, _service.CurrentStatus.CriticalChannels);
    }

    [Fact]
    public async Task StatusChangedEvent_FiresOnLevelChange_NotOnEveryEvaluation()
    {
        var channel = MakeChannel();

        await EvaluateAsync(-10.0, channel); // Normal（首评即基线，快照未变不触发）
        Assert.Empty(_statusChanges);

        await EvaluateAsync(-10.35, channel); // → Alarm
        Assert.Single(_statusChanges);
        Assert.Equal(GlobalAlarmLevel.Alarm, _statusChanges[0].Level);

        await EvaluateAsync(-10.35, channel); // 仍 Alarm（快照未变，不再触发）
        Assert.Single(_statusChanges);
    }

    [Fact]
    public async Task WorstChannelWins_MultipleChannelsMixedLevels()
    {
        await EvaluateAsync(-10.0, MakeChannel(id: 1));  // 正常
        await EvaluateAsync(-10.25, MakeChannel(id: 2)); // Warning 超限
        await EvaluateAsync(-10.35, MakeChannel(id: 3)); // Critical 超限

        var status = _service.CurrentStatus;
        Assert.Equal(GlobalAlarmLevel.Alarm, status.Level);
        Assert.Equal(1, status.CriticalChannels);
        Assert.Equal(1, status.WarningChannels);
        Assert.Equal(0, status.ApproachChannels);
    }

    [Fact]
    public async Task WmChannel_ToleranceAndApproachTracked()
    {
        var wmSettings = new WavelengthServiceSettings
        {
            ChannelSpecs = new List<WavelengthServiceChannelSpec>
            {
                new() { ChannelIndex = 0, ChannelName = "WM-CH0", SpecWavelengthNm = 1310.0, AlarmDeltaNm = 0.2, IsEnabled = true }
            }
        };
        var spec = wmSettings.ChannelSpecs[0];

        // 接近区：Δ=0.17 ∈ (0.16, 0.2]
        await _service.EvaluateWavelengthServiceChannelAsync(DateTime.Now, 0, 1310.17, spec, wmSettings, "WM");
        Assert.Equal(GlobalAlarmLevel.Warning, _service.CurrentStatus.Level);
        Assert.Equal(1, _service.CurrentStatus.ApproachChannels);

        // Critical 超限：Δ=0.35 > 0.3
        await _service.EvaluateWavelengthServiceChannelAsync(DateTime.Now, 0, 1310.35, spec, wmSettings, "WM");
        Assert.Equal(GlobalAlarmLevel.Alarm, _service.CurrentStatus.Level);

        // 恢复
        await _service.EvaluateWavelengthServiceChannelAsync(DateTime.Now, 0, 1310.00, spec, wmSettings, "WM");
        Assert.Equal(GlobalAlarmLevel.Normal, _service.CurrentStatus.Level);
    }

    public void Dispose() => _db.Dispose();
}
