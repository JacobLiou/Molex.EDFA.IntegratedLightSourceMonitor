using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Tests.TestHelpers;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class RuntimeHealthEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WmCadence_SilenceThresholdIsThreeTimesExpectedInterval()
    {
        var state = SourceState(expectedSeconds: 100);
        state.LastSuccessAt = Now.AddSeconds(-101);

        var result = RuntimeHealthEvaluator.EvaluateSource(state, Now, acquisitionRunning: true);

        Assert.Equal(TimeSpan.FromSeconds(300), result.SilenceThreshold);
        Assert.Equal(RuntimeHealthLevel.Normal, result.Level);
    }

    [Fact]
    public void StoragePendingBeyondWriteCadence_IsCritical()
    {
        var state = new StorageHealthState
        {
            Stream = StorageStreamKind.Pd,
            ExpectedInterval = TimeSpan.FromSeconds(5),
            PendingDataSince = Now.AddSeconds(-31)
        };

        var result = RuntimeHealthEvaluator.EvaluateStorage(
            [state], new HashSet<StorageStreamKind> { StorageStreamKind.Pd }, Now);

        Assert.Equal(RuntimeHealthLevel.Critical, result.Level);
    }

    [Fact]
    public void DataTrustedUntil_UsesOldestSuccessAcrossSources()
    {
        var oldest = Now.AddSeconds(-100);
        var sources = new[]
        {
            SourceSnapshot("PD:A", Now.AddSeconds(-5)),
            SourceSnapshot("WM", oldest)
        };

        Assert.Equal(oldest, RuntimeHealthEvaluator.GetDataTrustedUntil(sources));
        Assert.Null(RuntimeHealthEvaluator.GetDataTrustedUntil(
            [sources[0], SourceSnapshot("WBA:B", null)]));
    }

    [Fact]
    public void Overall_UnverifiedExternalChannelsDoNotBlockCoreNormal()
    {
        var snapshot = RuntimeHealthSnapshot.Initial(Now) with
        {
            Sources = [SourceSnapshot("PD:A", Now.AddSeconds(-1))],
            Storage = new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Normal },
            Email = new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Unknown },
            Tms = new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Unknown }
        };

        Assert.Equal(RuntimeHealthLevel.Normal, RuntimeHealthEvaluator.CombineOverall(snapshot));
    }

    [Fact]
    public void DailyReport_ContainsSourceAlarmAndBacklogEvidence()
    {
        var localization = new FakeLocalizationService();
        var snapshot = RuntimeHealthSnapshot.Initial(Now) with
        {
            GeneratedAt = Now,
            OverallLevel = RuntimeHealthLevel.Normal,
            Sources = [SourceSnapshot("PD:A", Now.AddSeconds(-1))],
            Storage = new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Normal },
            Email = new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Normal },
            Tms = new ComponentHealthSnapshot { Level = RuntimeHealthLevel.Normal, Summary = "sync ok" },
            AlarmCount24h = 12,
            CriticalAlarmCount24h = 3,
            TmsPendingCount = 7
        };

        var subject = HealthReportBuilder.BuildDailySubject(localization, snapshot);
        var body = HealthReportBuilder.BuildDailyBody(localization, snapshot);

        Assert.Contains("每日健康报告", subject);
        Assert.Contains("PD:A", body);
        Assert.Contains("12", body);
        Assert.Contains("3", body);
        Assert.Contains("7", body);
        Assert.Contains("sync ok", body);
    }

    private static SourceHealthState SourceState(int expectedSeconds) => new()
    {
        SourceKey = "PD:A",
        Kind = AcquisitionSourceKind.Pd,
        DeviceSn = "A",
        StartedAt = Now.AddMinutes(-10),
        ExpectedInterval = TimeSpan.FromSeconds(expectedSeconds)
    };

    private static SourceHealthSnapshot SourceSnapshot(string key, DateTimeOffset? lastSuccess) => new()
    {
        SourceKey = key,
        Kind = AcquisitionSourceKind.Pd,
        DeviceSn = key,
        Level = RuntimeHealthLevel.Normal,
        LastSuccessAt = lastSuccess,
        ExpectedInterval = TimeSpan.FromSeconds(5)
    };
}
