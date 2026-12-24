using System.IO;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Inspection;
using LightSourceMonitor.Services.Stability;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class MorningInspectionServiceTests
{
    [Fact]
    public async Task Inspection_PrioritizesSourceHealthAndIncludesEvidenceStationsAndReport()
    {
        using var temp = new TempRuntimeDirectory();
        using var db = new SqliteTestDb();
        var (catalog, channel) = CreateCatalog();
        await SeedLatestAsync(db, channel, power: -10.17);
        var health = new RuntimeHealthSnapshot
        {
            Sources =
            [
                new SourceHealthSnapshot
                {
                    SourceKey = "PD:SN-A",
                    DeviceSn = "SN-A",
                    Kind = AcquisitionSourceKind.Pd,
                    Level = RuntimeHealthLevel.Critical,
                    ConsecutiveFailures = 4,
                    SilenceThreshold = TimeSpan.FromSeconds(30)
                }
            ]
        };
        var stability = new ChannelStabilitySnapshot
        {
            ChannelId = channel.Id,
            MetricKind = StabilityMetricKind.Power,
            DeviceSN = channel.DeviceSN,
            ChannelName = channel.ChannelName,
            Status = ChannelStabilityStatus.Degraded,
            StdDev1h = 0.05,
            DriftRate1h = -0.02,
            BaselineRatio = 4,
            BaselineSampleCount = 60
        };
        var service = CreateService(temp, db, catalog, health, [stability], DatabaseBackupState.Failed);

        var report = await service.GenerateAsync();

        Assert.Equal(4, report.Items.Count);
        Assert.Equal(MorningInspectionCategory.SourceHealth, report.Items[0].Category);
        Assert.Equal(MorningInspectionSeverity.Critical, report.Items[0].Severity);
        Assert.Contains(report.Items, item => item.Category == MorningInspectionCategory.StabilityDeviation);
        Assert.Contains(report.Items, item => item.Category == MorningInspectionCategory.SpecApproach);
        Assert.Contains(report.Items, item => item.Category == MorningInspectionCategory.BackupHealth);
        var stabilityItem = report.Items.Single(item => item.Category == MorningInspectionCategory.StabilityDeviation);
        Assert.Equal("A12", Assert.Single(stabilityItem.Stations));

        var path = await service.ExportAsync(report);
        var markdown = await File.ReadAllTextAsync(path);
        Assert.Contains("summary", markdown);
        Assert.Contains("A12", markdown);
    }

    [Fact]
    public async Task HealthyState_ProducesNoIssueListAndCleanReport()
    {
        using var temp = new TempRuntimeDirectory();
        using var db = new SqliteTestDb();
        var (catalog, channel) = CreateCatalog();
        await SeedLatestAsync(db, channel, power: -10.0);
        var stability = new ChannelStabilitySnapshot
        {
            ChannelId = channel.Id,
            MetricKind = StabilityMetricKind.Power,
            DeviceSN = channel.DeviceSN,
            ChannelName = channel.ChannelName,
            Status = ChannelStabilityStatus.Normal
        };
        var service = CreateService(temp, db, catalog, new RuntimeHealthSnapshot(), [stability], DatabaseBackupState.Success);

        var report = await service.GenerateAsync();
        var path = await service.ExportAsync(report);
        var markdown = await File.ReadAllTextAsync(path);

        Assert.Empty(report.Items);
        Assert.Contains("clean", markdown);
    }

    private static MorningInspectionService CreateService(
        TempRuntimeDirectory temp,
        SqliteTestDb db,
        IChannelCatalog catalog,
        RuntimeHealthSnapshot health,
        IReadOnlyList<ChannelStabilitySnapshot> snapshots,
        DatabaseBackupState backupState)
    {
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
        return new MorningInspectionService(
            new StubHealthService(health),
            new StubStabilityService(snapshots),
            catalog,
            new StubBackupService(backupState),
            db.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(topology), temp.Paths, new TestTimeProvider(),
            Options.Create(new MorningInspectionOptions()), new FakeLocalizationService());
    }

    private static (IChannelCatalog Catalog, LaserChannel Channel) CreateCatalog()
    {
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
                            AlarmDelta = 0.2
                        }
                    ]
                }
            ]
        };
        var catalog = new ChannelCatalog(Options.Create(driver));
        return (catalog, catalog.GetEnabledChannels().Single());
    }

    private static async Task<MeasurementRecord> SeedLatestAsync(SqliteTestDb db, LaserChannel channel, double power)
    {
        var record = new MeasurementRecord
        {
            ChannelId = channel.Id,
            Timestamp = DateTime.Now,
            Power = power,
            Wavelength = 1550
        };
        await using var ctx = db.NewDbContext();
        ctx.MeasurementRecords.Add(record);
        await ctx.SaveChangesAsync();
        return record;
    }

    private sealed class StubHealthService : IRuntimeHealthService
    {
        public StubHealthService(RuntimeHealthSnapshot snapshot) => CurrentSnapshot = snapshot;
        public RuntimeHealthSnapshot CurrentSnapshot { get; }
        public event Action<RuntimeHealthSnapshot>? SnapshotChanged { add { } remove { } }
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubStabilityService : IChannelStabilityService
    {
        private readonly IReadOnlyList<ChannelStabilitySnapshot> _snapshots;
        public StubStabilityService(IReadOnlyList<ChannelStabilitySnapshot> snapshots) => _snapshots = snapshots;
        public event Action? SnapshotsChanged { add { } remove { } }
        public IReadOnlyList<ChannelStabilitySnapshot> GetCurrentSnapshots() => _snapshots;
        public Task<AlarmAssessment?> ObservePowerAsync(MeasurementRecord record, LaserChannel channel,
            TimeSpan expectedSampleInterval, CancellationToken cancellationToken = default) =>
            Task.FromResult<AlarmAssessment?>(null);
        public Task<AlarmAssessment?> ObserveWavelengthAsync(DateTime timestamp, int wmChannelIndex,
            double wavelengthNm, WavelengthServiceChannelSpec spec, string queryDeviceId,
            TimeSpan expectedSampleInterval, CancellationToken cancellationToken = default) =>
            Task.FromResult<AlarmAssessment?>(null);
        public Task<IReadOnlyList<ChannelStabilityRecord>> GetHistoryAsync(int channelId,
            StabilityMetricKind kind, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ChannelStabilityRecord>>([]);
    }

    private sealed class StubBackupService : IDatabaseBackupService
    {
        public StubBackupService(DatabaseBackupState state) => Status = new DatabaseBackupSnapshot { State = state, LastError = "backup failed" };
        public DatabaseBackupSnapshot Status { get; }
        public Task<DatabaseBackupSnapshot> BackupNowAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status);
    }
}
