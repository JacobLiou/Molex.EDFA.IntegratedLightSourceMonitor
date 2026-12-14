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
/// 告警邮件节流：同 key（SN+通道名+告警类型）在最小间隔内只发一封（README 点名「邮件节流窗口」）。
/// 已知限制：DateTime.UtcNow 不可注入，只验证窗口内抑制，不验证窗口过期后放行。
/// </summary>
public class AlarmServiceEmailThrottleTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly FakeEmailService _email = new();
    private readonly AlarmService _service;

    private static LaserChannel MakeChannel(int id, string name) => new()
    {
        Id = id, DeviceSN = "SN-A", ChannelIndex = id, ChannelName = name,
        SpecPowerMin = -10.5, SpecPowerMax = -9.5, AlarmDelta = 0.2, SpecWavelength = 1550.0
    };

    public AlarmServiceEmailThrottleTests()
    {
        _service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions { MinIntervalMinutes = 30 }));
    }

    private Task RaisePowerAlarmAsync(LaserChannel channel, double power = -10.4) =>
        _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id, Timestamp = DateTime.Now, Power = power, Wavelength = 1550.0
        }, channel);

    private static async Task UntilAsync(Func<bool> condition, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(25);
        }
        Assert.Fail(timeoutMessage);
    }

    [Fact]
    public async Task SameKey_RapidRepeat_SendsOnlyOneEmail()
    {
        var channel = MakeChannel(1, "CH1");

        await RaisePowerAlarmAsync(channel);
        await RaisePowerAlarmAsync(channel);
        await RaisePowerAlarmAsync(channel);

        // 首封邮件异步发出
        await UntilAsync(() => _email.Calls.Count >= 1, "首封告警邮件未发出");
        await Task.Delay(300); // 留出后续两封（若节流失效）的时间
        Assert.Single(_email.Calls);
    }

    [Fact]
    public async Task DifferentChannels_BothSendEmails()
    {
        await RaisePowerAlarmAsync(MakeChannel(1, "CH1"));
        await RaisePowerAlarmAsync(MakeChannel(2, "CH2"));

        await UntilAsync(() => _email.Calls.Count >= 2, "两路告警邮件未全部发出");
        Assert.Equal(2, _email.Calls.Count);
        Assert.Equal(["CH1", "CH2"], _email.Calls.Select(c => c.ChannelName).OrderBy(n => n).ToList());
    }

    [Fact]
    public async Task DifferentAlarmTypes_BothSendEmails()
    {
        var channel = MakeChannel(1, "CH1");

        // PowerDrift（PD 链路）
        await RaisePowerAlarmAsync(channel);

        // WavelengthDrift（WM 链路，同 SN 同通道名 → 仅类型不同）
        await _service.EvaluateWavelengthServiceChannelAsync(
            DateTime.Now, 0, 1315.0,
            new WavelengthServiceChannelSpec { ChannelIndex = 0, ChannelName = "CH1", SpecWavelengthNm = 1310.0, AlarmDeltaNm = 0.05 },
            new WavelengthServiceSettings(), "SN-A");

        await UntilAsync(() => _email.Calls.Count >= 2, "两种类型告警邮件未全部发出");
        Assert.Equal(2, _email.Calls.Count);
    }

    [Fact]
    public async Task MinIntervalMinutes_ClampedToAtLeast30()
    {
        // 配置 5 分钟也会被钳到 30 分钟：窗口内第二次告警仍被抑制
        var service = new AlarmService(_db.Services, NullLogger<AlarmService>.Instance, _email,
            Options.Create(new AlarmEmailOptions { MinIntervalMinutes = 5 }));
        var channel = MakeChannel(9, "CH9");

        await service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id, Timestamp = DateTime.Now, Power = -10.4, Wavelength = 1550.0
        }, channel);
        await service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id, Timestamp = DateTime.Now, Power = -10.5, Wavelength = 1550.0
        }, channel);

        await UntilAsync(() => _email.Calls.Count >= 1, "首封告警邮件未发出");
        await Task.Delay(300);
        Assert.Single(_email.Calls);
    }

    [Fact]
    public async Task SuccessfulSend_MarksEmailSentAndPersists()
    {
        var channel = MakeChannel(1, "CH1");

        await RaisePowerAlarmAsync(channel);

        await UntilAsync(() =>
        {
            using var ctx = _db.NewDbContext();
            return ctx.AlarmEvents.AsNoTracking().Any(a => a.EmailSent);
        }, "告警未标记 EmailSent");
    }

    public void Dispose() => _db.Dispose();
}
