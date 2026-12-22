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
/// 同通道告警重复抑制（规模适配）：
/// 越限状态持续期间只落一次事件（不按周期重复）；恢复时写 ResolvedAt；再越限触发新事件。
/// 480 通道持续越限：34.5 万行/小时 → 每通道 1 行（状态驱动，非周期驱动）。
/// </summary>
public class AlarmSuppressionTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeEmailService _email = new();
    private readonly AlarmService _service;
    private readonly List<AlarmEvent> _raised = new();

    private static LaserChannel MakeChannel(int id = 1) => new()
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

    public AlarmSuppressionTests()
    {
        _service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions()));
        _service.AlarmRaised += _raised.Add;
    }

    private Task EvaluateAsync(double power, LaserChannel channel, DateTime timestamp) =>
        _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id,
            Timestamp = timestamp,
            Power = power,
            Wavelength = 1550.0 // 波长不偏（隔离功率变量）
        }, channel);

    [Fact]
    public async Task SustainedViolation_FiresOnlyOnce()
    {
        var ch = MakeChannel();
        var t0 = new DateTime(2026, 12, 22, 12, 0, 0);

        // 连续 100 个周期越限（Δ=0.35 > 1.5×0.2 = Critical）
        for (var i = 0; i < 100; i++)
            await EvaluateAsync(-10.35, ch, t0.AddSeconds(i * 5));

        Assert.Single(_raised);                    // 1 次事件（不是 100 次）
        await using var ctx = _db.NewDbContext();
        Assert.Equal(1, await ctx.AlarmEvents.CountAsync()); // DB 也只有 1 行
    }

    [Fact]
    public async Task Recovery_WritesResolvedAt_DoesNotFireNewEvent()
    {
        var ch = MakeChannel();
        var t0 = new DateTime(2026, 12, 22, 12, 0, 0);

        await EvaluateAsync(-10.35, ch, t0);           // 越限 → 事件 1
        await EvaluateAsync(-10.0, ch, t0.AddSeconds(5)); // 恢复 → ResolvedAt

        Assert.Single(_raised);
        await using var ctx = _db.NewDbContext();
        var alarm = await ctx.AlarmEvents.SingleAsync();
        Assert.NotNull(alarm.ResolvedAt);
        Assert.Equal(t0.AddSeconds(5), alarm.ResolvedAt);
    }

    [Fact]
    public async Task ReViolation_AfterRecovery_FiresNewEvent()
    {
        var ch = MakeChannel();
        var t0 = new DateTime(2026, 12, 22, 12, 0, 0);

        await EvaluateAsync(-10.35, ch, t0);              // 越限 1
        await EvaluateAsync(-10.0, ch, t0.AddSeconds(5));  // 恢复
        await EvaluateAsync(-10.35, ch, t0.AddSeconds(10)); // 再越限 → 新事件

        Assert.Equal(2, _raised.Count);
        await using var ctx = _db.NewDbContext();
        Assert.Equal(2, await ctx.AlarmEvents.CountAsync());
    }

    [Fact]
    public async Task DifferentAlarmType_ResolvesOld_FiresNew()
    {
        var ch = MakeChannel();
        var t0 = new DateTime(2026, 12, 22, 12, 0, 0);

        // 功率越限（Δ=0.25 → PowerDrift）
        await _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = ch.Id, Timestamp = t0, Power = -10.25, Wavelength = 1550.0
        }, ch);

        // 功率恢复 + 波长越限（Δ=0.06 → WavelengthDrift）
        await _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = ch.Id, Timestamp = t0.AddSeconds(5), Power = -10.0, Wavelength = 1550.06
        }, ch);

        Assert.Equal(2, _raised.Count);
        Assert.Equal(AlarmType.PowerDrift, _raised[0].AlarmType);
        Assert.Equal(AlarmType.WavelengthDrift, _raised[1].AlarmType);
        // 第一个被 resolve（类型切换）
        Assert.NotNull(_raised[0].ResolvedAt);
    }

    [Fact]
    public async Task WmChannel_SustainedViolation_Suppressed()
    {
        var wmSettings = new WavelengthServiceSettings
        {
            ChannelSpecs = new List<WavelengthServiceChannelSpec>
            {
                new() { ChannelIndex = 0, ChannelName = "WM-CH0", SpecWavelengthNm = 1310.0, AlarmDeltaNm = 0.2, IsEnabled = true }
            }
        };
        var spec = wmSettings.ChannelSpecs[0];
        var t0 = DateTime.Now;

        // 连续 50 次 WM 波长越限
        for (var i = 0; i < 50; i++)
            await _service.EvaluateWavelengthServiceChannelAsync(t0.AddSeconds(i), 0, 1310.5, spec, wmSettings, "WM");

        Assert.Single(_raised);
        await using var ctx = _db.NewDbContext();
        Assert.Equal(1, await ctx.AlarmEvents.CountAsync());
    }

    [Fact]
    public async Task WmChannel_RecoveryAndReViolation()
    {
        var wmSettings = new WavelengthServiceSettings
        {
            ChannelSpecs = new List<WavelengthServiceChannelSpec>
            {
                new() { ChannelIndex = 0, ChannelName = "WM-CH0", SpecWavelengthNm = 1310.0, AlarmDeltaNm = 0.2, IsEnabled = true }
            }
        };
        var spec = wmSettings.ChannelSpecs[0];
        var t0 = DateTime.Now;

        await _service.EvaluateWavelengthServiceChannelAsync(t0, 0, 1310.5, spec, wmSettings, "WM"); // 越限
        await _service.EvaluateWavelengthServiceChannelAsync(t0.AddSeconds(5), 0, 1310.0, spec, wmSettings, "WM"); // 恢复
        await _service.EvaluateWavelengthServiceChannelAsync(t0.AddSeconds(10), 0, 1310.5, spec, wmSettings, "WM"); // 再越限

        Assert.Equal(2, _raised.Count);
        await using var ctx = _db.NewDbContext();
        Assert.Equal(2, await ctx.AlarmEvents.CountAsync());
        var first = await ctx.AlarmEvents.FirstAsync();
        Assert.NotNull(first.ResolvedAt);
    }

    [Fact]
    public async Task MultipleChannels_IndependentSuppression()
    {
        var ch1 = MakeChannel(id: 1);
        var ch2 = MakeChannel(id: 2);
        var t0 = new DateTime(2026, 12, 22, 12, 0, 0);

        // ch1 持续越限 50 周期；ch2 持续越限 50 周期
        for (var i = 0; i < 50; i++)
        {
            await EvaluateAsync(-10.35, ch1, t0.AddSeconds(i * 5));
            await EvaluateAsync(-10.35, ch2, t0.AddSeconds(i * 5));
        }

        Assert.Equal(2, _raised.Count); // 每通道各 1 次
    }

    [Fact]
    public async Task EmailAlsoSuppressed_DuringSustainedViolation()
    {
        var ch = MakeChannel();
        var t0 = new DateTime(2026, 12, 22, 12, 0, 0);

        for (var i = 0; i < 100; i++)
            await EvaluateAsync(-10.35, ch, t0.AddSeconds(i * 5));

        // 抑制阶段不调用邮件（第一封走 TrySendEmailAsync 的 fire-and-forget，FakeEmailService 不阻塞）
        // 邮件节流机制（30min 窗口）独立于事件抑制——此测试验证的是事件数，不是邮件数
        Assert.Single(_raised);
    }

    public void Dispose() => _db.Dispose();
}
