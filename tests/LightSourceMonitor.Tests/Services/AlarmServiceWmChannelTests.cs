using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>WM 波长服务表格告警（EvaluateWavelengthServiceChannelAsync）的分级与门禁逻辑。</summary>
public class AlarmServiceWmChannelTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeEmailService _email = new();
    private readonly AlarmService _service;
    private readonly List<AlarmEvent> _raised = new();

    private static WavelengthServiceChannelSpec MakeSpec(int index = 3, double specNm = 1310.0, double deltaNm = 0.1,
        bool enabled = true) => new()
    {
        ChannelIndex = index, ChannelName = "WM路4", SpecWavelengthNm = specNm, AlarmDeltaNm = deltaNm, IsEnabled = enabled
    };

    public AlarmServiceWmChannelTests()
    {
        _service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions()));
        _service.AlarmRaised += _raised.Add;
    }

    private Task EvaluateAsync(double measuredNm, WavelengthServiceChannelSpec spec,
        WavelengthServiceSettings? settings = null) =>
        _service.EvaluateWavelengthServiceChannelAsync(
            new DateTime(2026, 12, 14, 12, 0, 0), 3, measuredNm, spec,
            settings ?? new WavelengthServiceSettings(), "WM-DEV");

    [Fact]
    public async Task DisabledSpec_NoAlarm()
    {
        await EvaluateAsync(1315.0, MakeSpec(enabled: false));

        Assert.Empty(_raised);
        await using var ctx = _db.NewDbContext();
        Assert.Equal(0, await ctx.AlarmEvents.CountAsync());
    }

    [Fact]
    public async Task NonPositiveSpecWavelength_NoAlarm()
    {
        await EvaluateAsync(1315.0, MakeSpec(specNm: 0));

        Assert.Empty(_raised);
    }

    [Fact]
    public async Task DeltaWithinTolerance_NoAlarm()
    {
        await EvaluateAsync(1310.05, MakeSpec(deltaNm: 0.1)); // Δ=0.05 ≤ 0.1

        Assert.Empty(_raised);
    }

    [Fact]
    public async Task DeltaAboveTolerance_Warning()
    {
        await EvaluateAsync(1310.14, MakeSpec(deltaNm: 0.1)); // Δ≈0.14 ∈ (0.1, 0.15)

        var alarm = Assert.Single(_raised);
        Assert.Equal(AlarmType.WavelengthDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Warning, alarm.Level);
        Assert.Equal(1310.14, alarm.MeasuredValue, 3);
        Assert.Equal(1310.0, alarm.SpecValue, 3);
        Assert.Equal(0.14, alarm.Delta, 3);
    }

    [Fact]
    public async Task DeltaAbove150Percent_Critical()
    {
        await EvaluateAsync(1310.5, MakeSpec(deltaNm: 0.1)); // Δ=0.5 > 0.15

        var alarm = Assert.Single(_raised);
        Assert.Equal(AlarmLevel.Critical, alarm.Level);
    }

    [Fact]
    public async Task EffectiveDelta_FallsBackToDefaultWhenSpecZero()
    {
        // spec.AlarmDeltaNm=0 → 使用 wmSettings.DefaultWavelengthAlarmDeltaNm=0.06
        var settings = new WavelengthServiceSettings { DefaultWavelengthAlarmDeltaNm = 0.06 };
        await EvaluateAsync(1310.07, MakeSpec(deltaNm: 0), settings); // Δ=0.07 > 0.06 → Warning

        var alarm = Assert.Single(_raised);
        Assert.Equal(AlarmLevel.Warning, alarm.Level);
    }

    [Fact]
    public async Task ChannelId_EncodedAsWmAlarmChannel()
    {
        await EvaluateAsync(1310.5, MakeSpec(deltaNm: 0.1));

        var alarm = Assert.Single(_raised);
        Assert.Equal(WmAlarmChannelIds.Encode(3), alarm.ChannelId);
        Assert.True(WmAlarmChannelIds.IsWavelengthServiceAlarm(alarm.ChannelId));
    }

    [Fact]
    public async Task Alarm_PersistedToDatabase()
    {
        await EvaluateAsync(1310.5, MakeSpec(deltaNm: 0.1));

        await using var ctx = _db.NewDbContext();
        var saved = Assert.Single(await ctx.AlarmEvents.ToListAsync());
        Assert.Equal(WmAlarmChannelIds.Encode(3), saved.ChannelId);
        Assert.Equal(AlarmType.WavelengthDrift, saved.AlarmType);
    }

    public void Dispose() => _db.Dispose();
}
