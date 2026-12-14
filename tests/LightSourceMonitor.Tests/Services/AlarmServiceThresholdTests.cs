using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// 告警阈值分级判定（README 点名优先覆盖项）。
/// 功率漂移：Δ > AlarmDelta → Warning，Δ > 1.5×AlarmDelta → Critical（严格大于）。
/// 波长漂移：Δ > 0.05 → Warning，Δ > 0.1 → Critical；SpecWavelength ≤ 0 时不启用。
/// </summary>
public class AlarmServiceThresholdTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeEmailService _email = new();
    private readonly AlarmService _service;
    private readonly List<AlarmEvent> _raised = new();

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

    public AlarmServiceThresholdTests()
    {
        _service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions()));
        _service.AlarmRaised += _raised.Add;
    }

    private Task EvaluateAsync(double power, double wavelength, LaserChannel channel) =>
        _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id, Timestamp = new DateTime(2026, 12, 14, 12, 0, 0),
            Power = power, Wavelength = wavelength
        }, channel);

    private async Task<AlarmEvent> EvaluateAndCaptureAsync(double power, double wavelength, LaserChannel channel)
    {
        await EvaluateAsync(power, wavelength, channel);
        return Assert.Single(_raised);
    }

    [Fact]
    public async Task PowerDelta_BelowOrEqualToAlarmDelta_NoAlarm()
    {
        await EvaluateAsync(-10.0, 1550.0, MakeChannel());   // Δ=0
        await EvaluateAsync(-10.1, 1550.0, MakeChannel());    // Δ=0.1 < 0.2
        await EvaluateAsync(-10.2, 1550.0, MakeChannel());    // Δ=0.2 == AlarmDelta（严格大于才触发）

        Assert.Empty(_raised);
        await using var ctx = _db.NewDbContext();
        Assert.Equal(0, await ctx.AlarmEvents.CountAsync());
    }

    [Fact]
    public async Task PowerDelta_AboveAlarmDelta_Warning()
    {
        var alarm = await EvaluateAndCaptureAsync(-10.25, 1550.0, MakeChannel());

        Assert.Equal(AlarmType.PowerDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Warning, alarm.Level);
        Assert.Equal(0.25, alarm.Delta, 3);
        Assert.Equal(-10.0, alarm.SpecValue, 3);
        Assert.Equal(-10.25, alarm.MeasuredValue, 3);
        Assert.Equal(1, alarm.ChannelId);
    }

    [Fact]
    public async Task PowerDelta_Between1xAnd150x_Warning()
    {
        // Δ≈0.29 ∈ (0.2, 0.3)：超过 AlarmDelta 但未达 1.5× → Warning
        // （避免用 Δ==1.5× 的精确值：double 下 -10.3 的偏差会落在 0.3000000000000007，越界成 Critical）
        var alarm = await EvaluateAndCaptureAsync(-10.29, 1550.0, MakeChannel());

        Assert.Equal(AlarmType.PowerDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Warning, alarm.Level);
    }

    [Fact]
    public async Task PowerDelta_JustAbove150x_Critical()
    {
        var alarm = await EvaluateAndCaptureAsync(-10.31, 1550.0, MakeChannel()); // Δ≈0.31 > 0.3

        Assert.Equal(AlarmType.PowerDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Critical, alarm.Level);
    }

    [Fact]
    public async Task PowerDelta_NegativeDirectionAlsoTriggers()
    {
        var alarm = await EvaluateAndCaptureAsync(-9.5, 1550.0, MakeChannel()); // 向上漂移 Δ=0.5

        Assert.Equal(AlarmType.PowerDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Critical, alarm.Level);
        Assert.Equal(0.5, alarm.Delta, 3);
    }

    [Fact]
    public async Task ZeroAlarmDelta_DisablesPowerAlarm()
    {
        await EvaluateAsync(-9.0, 1550.0, MakeChannel(alarmDelta: 0));

        Assert.Empty(_raised);
    }

    [Fact]
    public async Task WavelengthDelta_Above005_Warning()
    {
        var alarm = await EvaluateAndCaptureAsync(-10.0, 1550.06, MakeChannel());

        Assert.Equal(AlarmType.WavelengthDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Warning, alarm.Level);
        Assert.Equal(0.06, alarm.Delta, 3);
        Assert.Equal(1550.0, alarm.SpecValue, 3);
    }

    [Fact]
    public async Task WavelengthDelta_Above01_Critical()
    {
        var alarm = await EvaluateAndCaptureAsync(-10.0, 1550.11, MakeChannel());

        Assert.Equal(AlarmType.WavelengthDrift, alarm.AlarmType);
        Assert.Equal(AlarmLevel.Critical, alarm.Level);
    }

    [Fact]
    public async Task WavelengthDelta_Below005_NoAlarm()
    {
        await EvaluateAsync(-10.0, 1550.04, MakeChannel());
        await EvaluateAsync(-10.0, 1549.96, MakeChannel());

        Assert.Empty(_raised);
    }

    [Fact]
    public async Task ZeroSpecWavelength_DisablesWavelengthAlarm()
    {
        await EvaluateAsync(-10.0, 1560.0, MakeChannel(specWavelength: 0));

        Assert.Empty(_raised);
    }

    [Fact]
    public async Task PowerAlarm_TakesPrecedenceOverWavelength()
    {
        var alarm = await EvaluateAndCaptureAsync(-10.5, 1550.5, MakeChannel());

        Assert.Equal(AlarmType.PowerDrift, alarm.AlarmType);
        Assert.Single(_raised);
    }

    [Fact]
    public async Task Alarm_PersistedToDatabase()
    {
        await EvaluateAsync(-10.4, 1550.0, MakeChannel(id: 77));

        await using var ctx = _db.NewDbContext();
        var saved = Assert.Single(await ctx.AlarmEvents.ToListAsync());
        Assert.Equal(77, saved.ChannelId);
        Assert.Equal(AlarmType.PowerDrift, saved.AlarmType);
        Assert.Equal(AlarmLevel.Critical, saved.Level);
        Assert.Equal(new DateTime(2026, 12, 14, 12, 0, 0), saved.OccurredAt);
    }

    [Fact]
    public async Task AlarmRaisedEvent_FiresWithAlarm()
    {
        await EvaluateAsync(-10.25, 1550.0, MakeChannel());

        var alarm = Assert.Single(_raised);
        Assert.Equal(AlarmLevel.Warning, alarm.Level);
    }

    public void Dispose() => _db.Dispose();
}
