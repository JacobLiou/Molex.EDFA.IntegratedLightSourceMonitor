using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Stability;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class ChannelStabilityServiceTests
{
    [Fact]
    public async Task StableWindowsThenHighVolatility_PersistsAggregatesAndRaisesStabilityAssessment()
    {
        using var fixture = new StabilityFixture();
        var start = new DateTime(2026, 12, 23, 12, 0, 0);

        await fixture.FeedWindowAsync(start, Enumerable.Repeat(-10.0, 12));
        await fixture.FeedWindowAsync(start.AddMinutes(1), Enumerable.Repeat(-10.0, 12));
        await fixture.FeedWindowAsync(start.AddMinutes(2), Enumerable.Repeat(-10.0, 12));
        var normal = await fixture.FeedWindowAsync(start.AddMinutes(3), Enumerable.Repeat(-10.0, 12));
        var before = Assert.Single(fixture.Service.GetCurrentSnapshots());
        Assert.Equal(2, before.BaselineSampleCount);
        await fixture.FeedWindowAsync(start.AddMinutes(4),
            Enumerable.Range(0, 12).Select(index => index % 2 == 0 ? -10.0 : -10.2));
        var degraded = await fixture.FeedWindowAsync(start.AddMinutes(5), Enumerable.Repeat(-10.0, 12));

        Assert.NotNull(normal);
        Assert.Null(normal!.ViolationType);
        Assert.NotNull(degraded);
        Assert.Equal(AlarmType.StabilityDegraded, degraded!.ViolationType);
        Assert.Equal(AlarmLevel.Warning, degraded.Level);
        Assert.Equal(5, await fixture.Db.NewDbContext().ChannelStabilityRecords.CountAsync());
        var snapshot = Assert.Single(fixture.Service.GetCurrentSnapshots());
        Assert.Equal(ChannelStabilityStatus.Degraded, snapshot.Status);
        Assert.True(snapshot.BaselineRatio > 1);
        Assert.True(snapshot.StdDev15m > 0.05);
        var history = await fixture.Service.GetHistoryAsync(snapshot.ChannelId, StabilityMetricKind.Power,
            start.AddMinutes(-1), start.AddMinutes(5));
        Assert.Equal(5, history.Count);
    }

    [Fact]
    public async Task IncompleteWindow_IsInsufficientAndDoesNotRaiseAssessment()
    {
        using var fixture = new StabilityFixture();
        var start = new DateTime(2026, 12, 23, 12, 0, 0);

        await fixture.FeedWindowAsync(start, Enumerable.Repeat(-10.0, 6));
        var result = await fixture.FeedWindowAsync(start.AddMinutes(1), Enumerable.Repeat(-10.0, 12));

        Assert.Null(result);
        var snapshot = Assert.Single(fixture.Service.GetCurrentSnapshots());
        Assert.Equal(ChannelStabilityStatus.Insufficient, snapshot.Status);
        var record = Assert.Single(await fixture.Db.NewDbContext().ChannelStabilityRecords.ToListAsync());
        Assert.Equal(0.5, record.DataCompleteness, 2);
    }

    private sealed class StabilityFixture : IDisposable
    {
        private readonly ChannelStabilityService _service;
        private readonly LaserChannel _channel;

        public StabilityFixture()
        {
            Db = new SqliteTestDb();
            Time = new TestTimeProvider();
            var driver = new DriverSettings
            {
                Devices =
                [
                    new PdDeviceSettings
                    {
                        DeviceSN = "SN-A",
                        UsbAddress = "SIM",
                        Channels =
                        [
                            new PdChannelSettings
                            {
                                ChannelIndex = 0,
                                ChannelName = "CH1",
                                SpecPowerMin = -10.5,
                                SpecPowerMax = -9.5,
                                SpecWavelength = 1550,
                                AlarmDelta = 0.2
                            }
                        ]
                    }
                ]
            };
            _channel = new ChannelCatalog(Options.Create(driver)).GetEnabledChannels().Single();
            var options = new StabilityOptions
            {
                MinBaselineWindows = 2,
                BaselineWindowDays = 7,
                PowerNoiseFloorDbm = 0.02,
                PowerDriftFloorDbmPerHour = 0.005,
                MinDataCompleteness = 0.8,
                StdRatioThreshold = 3
            };
            _service = new ChannelStabilityService(
                Db.Services.GetRequiredService<IServiceScopeFactory>(),
                new ChannelCatalog(Options.Create(driver)),
                Options.Create(new WavelengthServiceSettings()),
                Options.Create(options),
                NullLogger<ChannelStabilityService>.Instance,
                Time);
            _service.SnapshotsChanged += () => _ = _service.GetCurrentSnapshots();
        }

        public SqliteTestDb Db { get; }
        public TestTimeProvider Time { get; }
        public IChannelStabilityService Service => _service;

        public async Task<AlarmAssessment?> FeedWindowAsync(DateTime start, IEnumerable<double> values)
        {
            Time.Advance(TimeSpan.FromMinutes(1));
            AlarmAssessment? result = null;
            var index = 0;
            foreach (var value in values)
            {
                var current = await _service.ObservePowerAsync(new MeasurementRecord
                {
                    ChannelId = _channel.Id,
                    Timestamp = start.AddSeconds(index++ * 5),
                    Power = value,
                    Wavelength = 1550
                }, _channel, TimeSpan.FromSeconds(5));
                if (current != null)
                    result = current;
            }
            return result;
        }

        public void Dispose() => Db.Dispose();
    }
}
