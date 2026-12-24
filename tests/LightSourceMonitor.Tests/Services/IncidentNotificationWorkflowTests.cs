using System.Net.Http;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Email;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class IncidentNotificationWorkflowTests
{
    [Fact]
    public async Task Maintenance_PersistsIncidentButSkipsNotificationWithReason()
    {
        using var db = new SqliteTestDb();
        using var server = new LoopbackHttpServer();
        var config = new FakeRuntimeJsonConfigService
        {
            Email = new EmailConfig { ApiUrl = server.BaseUri + "send", Recipients = "a@example.com" }
        };
        var maintenance = new FakeMaintenanceService();
        await maintenance.StartAsync(TimeSpan.FromHours(1), "planned");
        var provider = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        var email = new EmailService(
            provider.GetRequiredService<IHttpClientFactory>(), NullLogger<EmailService>.Instance, config,
            db.Services.GetRequiredService<IServiceScopeFactory>(), new FakeLocalizationService(),
            Options.Create(new DriverSettings { Mode = "Hardware" }), maintenance);
        var service = new AlarmService(db.Services, NullLogger<AlarmService>.Instance, email,
            Options.Create(new AlarmEmailOptions { ActivationSamples = 1, RecoverySamples = 1, AggregationWindowSeconds = 0 }));
        var channel = new LaserChannel
        {
            Id = 1,
            DeviceSN = "SN-A",
            ChannelIndex = 0,
            ChannelName = "CH1",
            SpecPowerMin = -10.5,
            SpecPowerMax = -9.5,
            AlarmDelta = 0.2,
            SpecWavelength = 1550
        };

        await service.EvaluateAsync(new MeasurementRecord
        {
            ChannelId = channel.Id,
            Timestamp = DateTime.Now,
            Power = -10.4,
            Wavelength = 1550
        }, channel);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await using var ctx = db.NewDbContext();
            if (await ctx.AlarmNotificationRecords.CountAsync() > 0)
            {
                var notification = Assert.Single(await ctx.AlarmNotificationRecords.ToListAsync());
                Assert.Equal(AlarmNotificationStatus.Skipped, notification.Status);
                Assert.Equal("MaintenanceWindow", notification.Reason);
                Assert.Equal(1, await ctx.AlarmEvents.CountAsync());
                Assert.Empty(server.Requests);
                return;
            }
            await Task.Delay(25);
        }
        Assert.Fail("Notification outcome was not persisted");
    }
}
