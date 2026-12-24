using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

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
            Options.Create(new AlarmEmailOptions
            {
                ActivationSamples = 1,
                RecoverySamples = 1,
                AggregationWindowSeconds = 1
            }));
    }

    private Task EvaluateAsync(LaserChannel channel, double power = -10.4, double wavelength = 1550.0) =>
        _service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id, Timestamp = DateTime.Now, Power = power, Wavelength = wavelength
        }, channel);

    private static async Task UntilAsync(Func<bool> condition, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.Fail(timeoutMessage);
    }

    [Fact]
    public async Task SameIncident_SustainedViolation_SendsOnlyOneStartDigest()
    {
        var channel = MakeChannel(1, "CH1");

        await EvaluateAsync(channel);
        await EvaluateAsync(channel);
        await EvaluateAsync(channel);

        await UntilAsync(() => _email.DigestCalls.Count >= 1, "首封告警摘要未发出");
        await Task.Delay(1200);
        Assert.Single(_email.DigestCalls);
        Assert.Equal(AlarmNotificationPhase.Started, _email.DigestCalls[0].Phase);
    }

    [Fact]
    public async Task DifferentChannelsSameDevice_AreAggregatedIntoOneDigest()
    {
        await EvaluateAsync(MakeChannel(1, "CH1"));
        await EvaluateAsync(MakeChannel(2, "CH2"));

        await UntilAsync(() => _email.DigestCalls.Count >= 1, "多通道摘要未发出");
        var digest = Assert.Single(_email.DigestCalls);
        Assert.Equal(2, digest.Items.Count);
        Assert.Equal(["CH1", "CH2"], digest.Items.Select(item => item.ChannelName).OrderBy(name => name).ToList());
    }

    [Fact]
    public async Task DifferentAlarmTypes_SendSeparateDigests()
    {
        var channel = MakeChannel(1, "CH1");
        await EvaluateAsync(channel);
        await _service.EvaluateWavelengthServiceChannelAsync(
            DateTime.Now, 0, 1315.0,
            new WavelengthServiceChannelSpec { ChannelIndex = 0, ChannelName = "CH1", SpecWavelengthNm = 1310.0, AlarmDeltaNm = 0.05 },
            new WavelengthServiceSettings(), "SN-A");

        await UntilAsync(() => _email.DigestCalls.Count >= 2, "两种类型摘要未全部发出");
        Assert.Equal(2, _email.DigestCalls.Count);
    }

    [Fact]
    public async Task RecoveryAndNewIncident_SendOneRecoveryAndRearmStart()
    {
        var channel = MakeChannel(1, "CH1");
        await EvaluateAsync(channel);
        await EvaluateAsync(channel, power: -10.0);
        await EvaluateAsync(channel);

        await UntilAsync(() => _email.DigestCalls.Count >= 3, "开始/恢复/再次开始摘要未全部发出");
        Assert.Equal(
            [AlarmNotificationPhase.Started, AlarmNotificationPhase.Recovered, AlarmNotificationPhase.Started],
            _email.DigestCalls.Select(digest => digest.Phase).ToList());
    }

    [Fact]
    public async Task Escalation_SendsOneStartAndOneEscalatedDigestForSameIncident()
    {
        var channel = MakeChannel(1, "CH1");
        await EvaluateAsync(channel, power: -10.25);
        await EvaluateAsync(channel, power: -10.35);

        await UntilAsync(() => _email.DigestCalls.Count >= 2, "开始/升级摘要未全部发出");
        Assert.Equal(
            [AlarmNotificationPhase.Started, AlarmNotificationPhase.Escalated],
            _email.DigestCalls.Select(digest => digest.Phase).ToList());
        Assert.Same(_email.DigestCalls[0].Items[0].Alarm, _email.DigestCalls[1].Items[0].Alarm);
    }

    [Fact]
    public async Task SuccessfulSend_MarksEmailSentAndPersists()
    {
        await EvaluateAsync(MakeChannel(1, "CH1"));

        await UntilAsync(() =>
        {
            using var ctx = _db.NewDbContext();
            return ctx.AlarmEvents.AsNoTracking().Any(a => a.EmailSent);
        }, "告警未标记 EmailSent");
        await using var ctx = _db.NewDbContext();
        var notification = Assert.Single(await ctx.AlarmNotificationRecords.ToListAsync());
        Assert.Equal(AlarmNotificationStatus.Success, notification.Status);
        Assert.Equal(AlarmNotificationPhase.Started, notification.Phase);
    }

    public void Dispose() => _db.Dispose();
}
