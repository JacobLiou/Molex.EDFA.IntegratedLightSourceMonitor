using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// 通道级实时区带快照（GetLiveChannelStates）：拓扑/总览等 UI 投影的状态源。
/// key 约定：PD 通道 = LaserChannel.Id；WM 波长服务 = WmAlarmChannelIds.Encode(index)。
/// </summary>
public class AlarmServiceLiveStateSnapshotTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeEmailService _email = new();
    private readonly AlarmService _service;

    public AlarmServiceLiveStateSnapshotTests()
    {
        _service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions()));
    }

    private static LaserChannel MakeChannel(int id) => new()
    {
        Id = id,
        DeviceSN = "SN-A",
        ChannelIndex = 0,
        ChannelName = "CH1",
        SpecPowerMin = -10.5,
        SpecPowerMax = -9.5,
        AlarmDelta = 0.2,
        SpecWavelength = 1550.0,
        IsEnabled = true
    };

    [Fact]
    public async Task PdEvaluation_RegistersChannelState()
    {
        var channel = MakeChannel(42);
        await _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id,
            Timestamp = DateTime.Now,
            Power = -10.0,
            Wavelength = channel.SpecWavelength
        }, channel);

        var states = _service.GetLiveChannelStates();

        Assert.True(states.ContainsKey(42));
        Assert.Equal(LiveChannelZone.Normal, states[42].Zone);
    }

    [Fact]
    public async Task PdViolation_ReportsViolationZone()
    {
        var channel = MakeChannel(7);
        await _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id,
            Timestamp = DateTime.Now,
            Power = -10.3, // Δ=0.3 > 0.2×1.5 → Critical 超限
            Wavelength = channel.SpecWavelength
        }, channel);

        var states = _service.GetLiveChannelStates();

        Assert.Equal(LiveChannelZone.Violation, states[7].Zone);
        Assert.Equal(AlarmLevel.Critical, states[7].Level);
    }

    [Fact]
    public void UnevaluatedChannel_NotPresent()
    {
        Assert.False(_service.GetLiveChannelStates().ContainsKey(12345));
    }

    [Fact]
    public async Task WmEvaluation_RegistersEncodedChannelId()
    {
        await _service.EvaluateWavelengthServiceChannelAsync(
            DateTime.Now,
            wmChannelIndex: 3,
            measuredWavelengthNm: 1550.2,
            new WavelengthServiceChannelSpec
            {
                ChannelIndex = 3,
                IsEnabled = true,
                ChannelName = "WM-CH4",
                SpecWavelengthNm = 1550.0
            },
            new WavelengthServiceSettings { DefaultWavelengthAlarmDeltaNm = 0.05 },
            queryDeviceId: "WM");

        var states = _service.GetLiveChannelStates();
        var encodedKey = WmAlarmChannelIds.Encode(3);

        Assert.True(states.ContainsKey(encodedKey));
        Assert.Equal(LiveChannelZone.Violation, states[encodedKey].Zone);
    }

    [Fact]
    public void StaleAfter_ExposedForConsumers()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), _service.LiveStateStaleAfter);
    }

    public void Dispose() => _db.Dispose();
}
