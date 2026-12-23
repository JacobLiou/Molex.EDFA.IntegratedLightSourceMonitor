using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Tms;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class RuntimeHealthServiceTests
{
    [Fact]
    public async Task SuccessfulSampleAndWrite_ProducesNormalTrustedSnapshot()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync();
        fixture.Acquisition.RaiseSample(Sample(true, true));
        fixture.Acquisition.RaiseStorageWrite(new StorageWriteResult(StorageStreamKind.Pd, true));

        await fixture.Service.RefreshAsync();
        var snapshot = fixture.Service.CurrentSnapshot;

        Assert.Equal(RuntimeHealthLevel.Normal, Assert.Single(snapshot.Sources).Level);
        Assert.Equal(RuntimeHealthLevel.Normal, snapshot.Storage.Level);
        Assert.Equal(RuntimeHealthLevel.Normal, snapshot.OverallLevel);
        Assert.NotNull(snapshot.DataTrustedUntil);
    }

    [Fact]
    public async Task FailedSample_DegradesThenEscalatesAfterDynamicSilenceThreshold()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync();
        fixture.Acquisition.RaiseSample(Sample(false, false));
        await fixture.Service.RefreshAsync();
        Assert.Equal(RuntimeHealthLevel.Warning, fixture.Service.CurrentSnapshot.Sources[0].Level);

        fixture.Time.Advance(TimeSpan.FromSeconds(31));
        await fixture.Service.RefreshAsync();
        var source = fixture.Service.CurrentSnapshot.Sources[0];
        Assert.Equal(RuntimeHealthLevel.Critical, source.Level);
        Assert.True(source.IsSilent);
        Assert.Equal(TimeSpan.FromSeconds(30), source.SilenceThreshold);
    }

    [Fact]
    public async Task IntentionalAcquisitionStop_DoesNotEscalateToCritical()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync();
        fixture.Acquisition.IsRunning = false;
        fixture.Time.Advance(TimeSpan.FromHours(1));

        await fixture.Service.RefreshAsync();

        Assert.Equal(RuntimeHealthLevel.Unknown, fixture.Service.CurrentSnapshot.Sources[0].Level);
    }

    [Fact]
    public async Task StorageWriteFailure_IsCriticalWithoutBlockingHealthEvaluation()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync();
        fixture.Acquisition.RaiseSample(Sample(true, true));
        fixture.Acquisition.RaiseStorageWrite(new StorageWriteResult(StorageStreamKind.Pd, false, "disk full"));

        await fixture.Service.RefreshAsync();

        Assert.Equal(RuntimeHealthLevel.Critical, fixture.Service.CurrentSnapshot.Storage.Level);
        Assert.Equal("disk full", fixture.Service.CurrentSnapshot.Storage.Error);
    }

    [Fact]
    public async Task DailyHealthEmail_PersistsReportDateAndDoesNotRepeat()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync(dailyEnabled: true);

        await fixture.Service.ProcessDailyHealthAsync(fixture.Service.CurrentSnapshot, CancellationToken.None);
        await fixture.Service.ProcessDailyHealthAsync(fixture.Service.CurrentSnapshot, CancellationToken.None);

        Assert.Single(fixture.Email.HealthCalls);
        Assert.Equal(fixture.Time.Now.ToString("yyyy-MM-dd"), fixture.Config.Email?.LastDailyHealthReportDate);
        Assert.NotNull(fixture.Config.Email?.LastDailyHealthSuccessAt);
    }

    [Fact]
    public async Task DailyHealthEmailFailure_RetriesOnlyAfterThrottle()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync(dailyEnabled: true);
        fixture.Email.ThrowOnSend = new InvalidOperationException("mail unavailable");

        await fixture.Service.ProcessDailyHealthAsync(fixture.Service.CurrentSnapshot, CancellationToken.None);
        await fixture.Service.ProcessDailyHealthAsync(fixture.Service.CurrentSnapshot, CancellationToken.None);
        Assert.Single(fixture.Email.HealthCalls);
        Assert.Equal("", fixture.Config.Email?.LastDailyHealthReportDate);

        fixture.Time.Advance(TimeSpan.FromMinutes(16));
        await fixture.Service.ProcessDailyHealthAsync(fixture.Service.CurrentSnapshot, CancellationToken.None);
        Assert.Equal(2, fixture.Email.HealthCalls.Count);
    }

    [Fact]
    public async Task HealthAlert_IsThrottledAndRearmsAfterRecovery()
    {
        await using var fixture = await RuntimeHealthFixture.CreateAsync();
        var critical = CriticalSnapshot(fixture.Time.Now, RuntimeHealthLevel.Critical);

        await fixture.Service.ProcessHealthAlertsAsync(critical, CancellationToken.None);
        await fixture.Service.ProcessHealthAlertsAsync(critical, CancellationToken.None);
        Assert.Single(fixture.Email.HealthCalls);

        await fixture.Service.ProcessHealthAlertsAsync(
            CriticalSnapshot(fixture.Time.Now, RuntimeHealthLevel.Normal), CancellationToken.None);
        await fixture.Service.ProcessHealthAlertsAsync(critical, CancellationToken.None);
        Assert.Equal(2, fixture.Email.HealthCalls.Count);
    }

    private static AcquisitionSampleResult Sample(bool success, bool persistable) => new(
        "PD:PD-A", AcquisitionSourceKind.Pd, "PD-A", DateTime.Now,
        success, success ? 1 : 0, persistable);

    private static RuntimeHealthSnapshot CriticalSnapshot(DateTimeOffset now, RuntimeHealthLevel level) =>
        RuntimeHealthSnapshot.Initial(now) with
        {
            OverallLevel = level,
            Sources =
            [
                new SourceHealthSnapshot
                {
                    SourceKey = "PD:PD-A",
                    Kind = AcquisitionSourceKind.Pd,
                    DeviceSn = "PD-A",
                    Level = level,
                    ExpectedInterval = TimeSpan.FromSeconds(5),
                    SilenceThreshold = TimeSpan.FromSeconds(30),
                    IsSilent = level == RuntimeHealthLevel.Critical
                }
            ]
        };

    private sealed class TestTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Advance(TimeSpan interval) => Now += interval;
    }

    private sealed class RuntimeHealthFixture : IAsyncDisposable
    {
        private readonly TmsUploadService _tmsService;
        private readonly SqliteTestDb _db;

        private RuntimeHealthFixture(bool dailyEnabled)
        {
            Time = new TestTimeProvider();
            Config = new FakeRuntimeJsonConfigService
            {
                Email = new EmailConfig
                {
                    ApiUrl = "http://loopback.invalid/email",
                    Recipients = "health@example.com",
                    DailyHealthEnabled = dailyEnabled,
                    DailyHealthHour = 8
                },
                Tms = new TmsConfig { IsEnabled = false }
            };
            Email = new FakeEmailService();
            Acquisition = new FakeAcquisitionService();
            _db = new SqliteTestDb();
            _tmsService = new TmsUploadService(_db.Services, NullLogger<TmsUploadService>.Instance, Config);
            var driver = new DriverSettings
            {
                Devices =
                [
                    new PdDeviceSettings
                    {
                        DeviceSN = "PD-A",
                        UsbAddress = "SIM",
                        Enabled = true,
                        Channels = [new PdChannelSettings { ChannelIndex = 0, IsEnabled = true }]
                    }
                ]
            };
            Service = new RuntimeHealthService(
                Acquisition,
                Email,
                _tmsService,
                Config,
                _db.Services.GetRequiredService<IServiceScopeFactory>(),
                new FakeLocalizationService(),
                Options.Create(driver),
                Options.Create(new WavelengthServiceSettings { TableChannelCount = 0 }),
                NullLogger<RuntimeHealthService>.Instance,
                Time);
        }

        public TestTimeProvider Time { get; }
        public FakeRuntimeJsonConfigService Config { get; }
        public FakeEmailService Email { get; }
        public FakeAcquisitionService Acquisition { get; }
        public RuntimeHealthService Service { get; }

        public static async Task<RuntimeHealthFixture> CreateAsync(bool dailyEnabled = false)
        {
            var fixture = new RuntimeHealthFixture(dailyEnabled);
            await fixture.Service.RefreshAsync();
            return fixture;
        }

        public ValueTask DisposeAsync()
        {
            Service.Dispose();
            _tmsService.Dispose();
            _db.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
