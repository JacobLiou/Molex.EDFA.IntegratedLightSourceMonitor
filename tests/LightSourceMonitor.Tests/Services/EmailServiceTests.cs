using System.Net.Http;
using System.Text.Json;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Email;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>邮件告警服务（HTTP API 载荷构造与等级过滤，本地回环假服务器）。</summary>
public class EmailServiceTests : IDisposable
{
    private readonly LoopbackHttpServer _server = new();
    private readonly EmailService _service;
    private readonly FakeRuntimeJsonConfigService _config = new();
    private readonly SqliteTestDb _db = new();
    private readonly ServiceProvider _provider;

    public EmailServiceTests()
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddDbContext<LightSourceMonitor.Data.MonitorDbContext>(
            _ => _.UseSqlite(_db.Connection));
        _provider = services.BuildServiceProvider();
        _service = new EmailService(
            _provider.GetRequiredService<IHttpClientFactory>(),
            NullLogger<EmailService>.Instance,
            _config,
            _provider.GetRequiredService<IServiceScopeFactory>(),
            new FakeLocalizationService(),
            Options.Create(new DriverSettings { Mode = "Hardware" }),
            new FakeMaintenanceService());
    }

    private static AlarmEvent MakeAlarm(AlarmLevel level = AlarmLevel.Critical) => new()
    {
        ChannelId = 42, OccurredAt = new DateTime(2026, 12, 14, 12, 0, 0),
        AlarmType = AlarmType.PowerDrift, Level = level,
        MeasuredValue = -10.5, SpecValue = -10.0, Delta = 0.5
    };

    [Fact]
    public async Task UnconfiguredApiUrl_SkipsSend()
    {
        _config.Email = new() { ApiUrl = "", Recipients = "a@x.com" };

        await _service.SendAlarmEmailAsync(MakeAlarm(), "CH1", "SN-A");

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task AlarmBelowMinLevel_SkipsSend()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com", MinAlarmLevel = AlarmLevel.Critical };

        await _service.SendAlarmEmailAsync(MakeAlarm(AlarmLevel.Warning), "CH1", "SN-A");

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task AlarmAtMinLevel_Sends()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com", MinAlarmLevel = AlarmLevel.Critical };

        await _service.SendAlarmEmailAsync(MakeAlarm(AlarmLevel.Critical), "CH1", "SN-A");

        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        Assert.Equal("/send", request.Path);
    }

    [Fact]
    public async Task SendBuildsExpectedPayload()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = " a@x.com ; b@x.com ; ", MinAlarmLevel = AlarmLevel.Warning };

        await _service.SendAlarmEmailAsync(MakeAlarm(AlarmLevel.Critical), "CH1", "SN-A", alarmThreshold: 0.15,
            specMin: -11.0, specMax: -9.0);

        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        using var doc = JsonDocument.Parse(request.Body);
        var payload = doc.RootElement;

        // 收件人按 ';'/',' 拆分、去空白，全部集结为分号分隔
        Assert.Equal("a@x.com;b@x.com", payload.GetProperty("to").GetString());
        Assert.Contains("严重告警", payload.GetProperty("subject").GetString());
        Assert.Contains("功率偏移", payload.GetProperty("subject").GetString());

        var body = payload.GetProperty("body").GetString();
        Assert.Contains("等级: 严重告警", body);
        Assert.Contains("设备SN: SN-A", body);
        Assert.Contains("通道名称: CH1", body);
        Assert.Contains("统一告警阈值: 0.150", body);
        Assert.Contains("测量值: -10.500", body);
        Assert.Contains("Spec值: -10.000", body);
        Assert.Contains("Delta值: 0.500", body);
        Assert.Contains("下限: -11.000", body);
        Assert.Contains("上限: -9.000", body);
    }

    [Fact]
    public async Task MultipleRecipients_AllJoinedBySemicolon()
    {
        // 多收件人（含逗号混写）全部集结进同一封邮件的 To，分号分隔
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com, b@x.com ; c@x.com", MinAlarmLevel = AlarmLevel.Warning };

        await _service.SendAlarmEmailAsync(MakeAlarm(AlarmLevel.Critical), "CH1", "SN-A");

        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal("a@x.com;b@x.com;c@x.com", doc.RootElement.GetProperty("to").GetString());
    }

    [Fact]
    public async Task TrendSummary_WithData_AppendedToBody()
    {
        // 通道 42 近 1 小时有采样 → 邮件正文附带趋势摘要
        var now = DateTime.Now;
        await using (var ctx = _db.NewDbContext())
        {
            ctx.MeasurementRecords.AddRange(
                new LightSourceMonitor.Models.MeasurementRecord { ChannelId = 42, Timestamp = now.AddMinutes(-30), Power = -10.0, Wavelength = 1550 },
                new LightSourceMonitor.Models.MeasurementRecord { ChannelId = 42, Timestamp = now.AddMinutes(-20), Power = -10.5, Wavelength = 1550 },
                new LightSourceMonitor.Models.MeasurementRecord { ChannelId = 42, Timestamp = now.AddMinutes(-10), Power = -11.0, Wavelength = 1550 });
            await ctx.SaveChangesAsync();
        }

        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com" };
        await _service.SendAlarmEmailAsync(MakeAlarm(AlarmLevel.Critical), "CH1", "SN-A");

        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        using var doc = JsonDocument.Parse(request.Body);
        var body = doc.RootElement.GetProperty("body").GetString();
        Assert.Contains("近1小时功率 (dBm)趋势 (3 点)", body);
        Assert.Contains("标准差 0.500", body); // -10.0/-10.5/-11.0 样本标准差(n-1)=0.5
        Assert.Contains("漂移方向: 下降", body);
    }

    [Fact]
    public async Task HttpFailure_ThrowsWithStatusCode()
    {
        _server.ResponseStatus = System.Net.HttpStatusCode.InternalServerError;
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com", MinAlarmLevel = AlarmLevel.Warning };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.SendAlarmEmailAsync(MakeAlarm(AlarmLevel.Critical), "CH1", "SN-A"));

        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task MissingChannelAndDevice_UsesFallbackLabels()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com" };

        await _service.SendAlarmEmailAsync(MakeAlarm(), null, null);

        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        using var doc = JsonDocument.Parse(request.Body);
        var body = doc.RootElement.GetProperty("body").GetString();
        Assert.Contains("设备SN: 未知设备", body);
        Assert.Contains("通道名称: 未知通道", body);
    }

    [Fact]
    public async Task HealthEmail_SendsPayloadAndRecordsSuccess()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com" };

        await _service.SendHealthEmailAsync("Health subject", "line1\r\nline2");

        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        using var doc = JsonDocument.Parse(request.Body);
        Assert.Equal("Health subject", doc.RootElement.GetProperty("subject").GetString());
        Assert.Equal("line1<br/>line2", doc.RootElement.GetProperty("body").GetString());
        Assert.Equal("Health", _service.DeliveryStatus.Operation);
        Assert.NotNull(_service.DeliveryStatus.LastSuccessAt);
        Assert.Null(_service.DeliveryStatus.LastError);
    }

    [Fact]
    public async Task HealthEmail_HttpFailureRecordsError()
    {
        _server.ResponseStatus = System.Net.HttpStatusCode.InternalServerError;
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com" };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.SendHealthEmailAsync("Health subject", "body"));

        Assert.Contains("500", _service.DeliveryStatus.LastError);
        Assert.Equal(1, _service.DeliveryStatus.ConsecutiveFailures);
        Assert.Null(_service.DeliveryStatus.LastSuccessAt);
    }

    [Fact]
    public async Task HealthEmail_Unconfigured_ThrowsWithoutNetwork()
    {
        _config.Email = new() { ApiUrl = "", Recipients = "" };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.SendHealthEmailAsync("Health subject", "body"));

        Assert.Contains("未配置", ex.Message);
        Assert.Empty(_server.Requests);
        Assert.NotNull(_service.DeliveryStatus.LastError);
    }

    [Fact]
    public async Task AlarmDigest_ContainsMultipleChannelsInOnePayload()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com", MinAlarmLevel = AlarmLevel.Warning };
        var digest = new AlarmDigest
        {
            DeviceSn = "SN-A",
            AlarmType = AlarmType.PowerDrift,
            Phase = AlarmNotificationPhase.Started,
            Level = AlarmLevel.Critical,
            OccurredAt = DateTime.Now,
            Items =
            [
                new AlarmDigestChannel { Alarm = MakeAlarm(), ChannelName = "CH1" },
                new AlarmDigestChannel { Alarm = MakeAlarm(), ChannelName = "CH2" }
            ]
        };

        var sent = await _service.SendAlarmDigestAsync(digest);

        Assert.True(sent);
        var request = Assert.Single(await _server.WaitRequestsAsync(1));
        using var doc = JsonDocument.Parse(request.Body);
        var body = doc.RootElement.GetProperty("body").GetString();
        Assert.Contains("涉及通道数: 2", body);
        Assert.Contains("通道 CH1", body);
        Assert.Contains("通道 CH2", body);
    }

    [Fact]
    public async Task SimulatedMode_DefaultBlocksEveryEmailPathWithoutNetwork()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com", AllowExternalSendInSimulated = false };
        var simulated = new EmailService(
            _provider.GetRequiredService<IHttpClientFactory>(), NullLogger<EmailService>.Instance, _config,
            _provider.GetRequiredService<IServiceScopeFactory>(), new FakeLocalizationService(),
            Options.Create(new DriverSettings { Mode = "Simulated" }),
            new FakeMaintenanceService());
        var digest = new AlarmDigest { Level = AlarmLevel.Critical, Items = [] };

        Assert.False(await simulated.SendAlarmEmailAsync(MakeAlarm(), "CH1", "SN-A"));
        Assert.False(await simulated.SendAlarmDigestAsync(digest));
        Assert.False(await simulated.SendHealthEmailAsync("health", "body"));

        Assert.Empty(_server.Requests);
        Assert.Equal("SimulatedExternalSendDisabled", simulated.DeliveryStatus.LastSkippedReason);
    }

    [Fact]
    public async Task SimulatedMode_ExplicitOverrideAllowsDeliberateSend()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com", AllowExternalSendInSimulated = true };
        var simulated = new EmailService(
            _provider.GetRequiredService<IHttpClientFactory>(), NullLogger<EmailService>.Instance, _config,
            _provider.GetRequiredService<IServiceScopeFactory>(), new FakeLocalizationService(),
            Options.Create(new DriverSettings { Mode = "Simulated" }),
            new FakeMaintenanceService());

        var sent = await simulated.SendHealthEmailAsync("health", "body");

        Assert.True(sent);
        Assert.Single(await _server.WaitRequestsAsync(1));
    }

    [Fact]
    public async Task MaintenanceWindow_SkipsEveryEmailPathWithoutNetwork()
    {
        _config.Email = new() { ApiUrl = _server.BaseUri + "send", Recipients = "a@x.com" };
        var maintenance = new FakeMaintenanceService();
        await maintenance.StartAsync(TimeSpan.FromHours(1), "planned");
        var service = new EmailService(
            _provider.GetRequiredService<IHttpClientFactory>(), NullLogger<EmailService>.Instance, _config,
            _provider.GetRequiredService<IServiceScopeFactory>(), new FakeLocalizationService(),
            Options.Create(new DriverSettings { Mode = "Hardware" }), maintenance);
        var digest = new AlarmDigest { Level = AlarmLevel.Critical, Items = [] };

        Assert.False(await service.SendAlarmEmailAsync(MakeAlarm(), "CH1", "SN-A"));
        Assert.False(await service.SendAlarmDigestAsync(digest));
        Assert.False(await service.SendHealthEmailAsync("health", "body"));

        Assert.Empty(_server.Requests);
        Assert.Equal("MaintenanceWindow", service.DeliveryStatus.LastSkippedReason);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _db.Dispose();
        _server.Dispose();
    }
}
