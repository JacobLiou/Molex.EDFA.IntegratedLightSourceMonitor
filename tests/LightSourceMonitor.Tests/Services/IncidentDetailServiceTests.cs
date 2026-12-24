using System.IO;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Incident;
using LightSourceMonitor.Services.Support;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class IncidentDetailServiceTests
{
    [Fact]
    public async Task DetailAckAndReport_ShareTimelineImpactAndNotifications()
    {
        using var temp = new TempRuntimeDirectory();
        using var db = new SqliteTestDb();
        var driver = new DriverSettings
        {
            Devices =
            [
                new PdDeviceSettings
                {
                    DeviceSN = "SN-A",
                    UsbAddress = "SIM",
                    Channels = [new PdChannelSettings { ChannelIndex = 0, ChannelName = "CH1", SpecPowerMin = -10.5, SpecPowerMax = -9.5 }]
                }
            ]
        };
        var catalog = new ChannelCatalog(Options.Create(driver));
        var channel = catalog.GetEnabledChannels().Single();
        var occurredAt = new DateTime(2026, 12, 23, 12, 0, 0);
        long incidentId;
        await using (var ctx = db.NewDbContext())
        {
            var incident = new AlarmEvent
            {
                ChannelId = channel.Id,
                OccurredAt = occurredAt,
                AlarmType = AlarmType.PowerDrift,
                Level = AlarmLevel.Critical,
                MeasuredValue = -10.4,
                SpecValue = -10,
                Delta = 0.4
            };
            ctx.AlarmEvents.Add(incident);
            ctx.AlarmEvents.Add(new AlarmEvent
            {
                ChannelId = channel.Id + 1,
                OccurredAt = occurredAt.AddSeconds(5),
                AlarmType = AlarmType.PowerDrift,
                Level = AlarmLevel.Warning
            });
            ctx.WbaMeasurementRecords.Add(new WbaMeasurementRecord
            {
                DeviceSN = "WBA-A",
                Timestamp = occurredAt.AddSeconds(10),
                Temperature0 = 25,
                Temperature1 = 26,
                Temperature2 = 27,
                Temperature3 = 28,
                Voltage0 = 12,
                Voltage1 = 12,
                Voltage2 = 12,
                Voltage3 = 12,
                AtmospherePressure = 1013
            });
            await ctx.SaveChangesAsync();
            incidentId = incident.Id;
            ctx.AlarmNotificationRecords.Add(new AlarmNotificationRecord
            {
                DigestId = "digest-1",
                AlarmEventId = incidentId,
                DeviceSN = "SN-A",
                AlarmType = AlarmType.PowerDrift,
                Phase = AlarmNotificationPhase.Started,
                OccurredAt = occurredAt.AddSeconds(10),
                Status = AlarmNotificationStatus.Success,
                ChannelCount = 1
            });
            await ctx.SaveChangesAsync();
        }
        var topology = new TopologySettings
        {
            Nodes =
            [
                new TopologyNodeSettings { Id = "rack-1", Kind = TopologyNodeKind.Rack, Label = "R1" },
                new TopologyNodeSettings { Id = "dev-a", Kind = TopologyNodeKind.Device, DeviceSn = "SN-A", ContainerId = "rack-1" },
                new TopologyNodeSettings { Id = "split-1", Kind = TopologyNodeKind.Splitter },
                new TopologyNodeSettings { Id = "station-1", Kind = TopologyNodeKind.Station, Label = "A12" }
            ],
            Links =
            [
                new TopologyLinkSettings { FromDeviceSn = "SN-A", FromChannelIndex = 0, ToNodeId = "split-1" },
                new TopologyLinkSettings { FromNodeId = "split-1", ToNodeId = "station-1" }
            ]
        };
        var buildInfo = new BuildInfoService(temp.Paths, Options.Create(topology));
        var service = new IncidentDetailService(
            db.Services.GetRequiredService<IServiceScopeFactory>(), catalog,
            Options.Create(new WavelengthServiceSettings()), Options.Create(topology), temp.Paths, buildInfo,
            new FakeLocalizationService(), Options.Create(new IncidentAnalysisOptions()));

        var detail = await service.GetAsync(incidentId);

        Assert.Equal("R1", detail.RackName);
        Assert.Equal("A12", Assert.Single(detail.Stations));
        Assert.Single(detail.Notifications);
        Assert.Single(detail.OtherIncidents);
        Assert.Contains("WBA 1 点", detail.EnvironmentSummary);
        Assert.NotNull(detail.Analysis);
        Assert.Contains("公共", string.Join(";", detail.Analysis.Recommendations));
        Assert.Contains(detail.Timeline, item => item.Kind == "Started");

        var acknowledged = await service.AcknowledgeAsync(incidentId, "Tightened connector");
        Assert.NotNull(acknowledged.Incident.AcknowledgedAt);
        Assert.Null(acknowledged.Incident.ResolvedAt);
        Assert.Equal("Tightened connector", acknowledged.Incident.AckNote);

        var path = await service.ExportAsync(incidentId);
        var report = await File.ReadAllTextAsync(path);
        Assert.Contains("R1", report);
        Assert.Contains("A12", report);
        Assert.Contains("Tightened connector", report);
        Assert.Contains("digest-1", report);
        Assert.Contains("分析与建议检查", report);
    }
}
