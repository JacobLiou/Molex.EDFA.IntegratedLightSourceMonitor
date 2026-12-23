using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Retention;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// 数据保留清理（DataRetentionService，演进日志 #10）：
/// PD / WM / WBA 三张测量表按 30 天、告警按 90 天；到期即删（不做「只删已同步」约束）。
/// </summary>
public class DataRetentionServiceTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly DataRetentionService _service;

    public DataRetentionServiceTests()
    {
        _service = new DataRetentionService(_db.Services, NullLogger<DataRetentionService>.Instance);
    }

    private async Task SeedAsync()
    {
        var now = DateTime.Now;
        var measOld = now.AddDays(-40);   // 测量表：超 30 天 → 删
        var measRecent = now.AddDays(-1); // 测量表：30 天内 → 留
        var alarmMid = now.AddDays(-40);   // 告警：90 天内 → 留
        var alarmOld = now.AddDays(-100);  // 告警：超 90 天 → 删

        await using var ctx = _db.NewDbContext();
        ctx.MeasurementRecords.AddRange(
            new MeasurementRecord { ChannelId = 1, Timestamp = measOld, Power = -10, Wavelength = 1550 },
            new MeasurementRecord { ChannelId = 1, Timestamp = measRecent, Power = -10, Wavelength = 1550 });
        ctx.WmMeasurementRecords.AddRange(
            new WmMeasurementRecord { Timestamp = measOld, QueryDeviceId = "D", ChannelIndex = 0, WavelengthNm = 1310, IsValid = true },
            new WmMeasurementRecord { Timestamp = measRecent, QueryDeviceId = "D", ChannelIndex = 0, WavelengthNm = 1310, IsValid = true });
        ctx.WbaMeasurementRecords.AddRange(
            new WbaMeasurementRecord { Timestamp = measOld, DeviceSN = "W", Temperature0 = 1, Temperature1 = 1, Temperature2 = 1, Temperature3 = 1, Voltage0 = 1, Voltage1 = 1, Voltage2 = 1, Voltage3 = 1, AtmospherePressure = 100 },
            new WbaMeasurementRecord { Timestamp = measRecent, DeviceSN = "W", Temperature0 = 1, Temperature1 = 1, Temperature2 = 1, Temperature3 = 1, Voltage0 = 1, Voltage1 = 1, Voltage2 = 1, Voltage3 = 1, AtmospherePressure = 100 });
        ctx.ChannelStabilityRecords.AddRange(
            new ChannelStabilityRecord { ChannelId = 1, MetricKind = StabilityMetricKind.Power, Timestamp = measOld },
            new ChannelStabilityRecord { ChannelId = 1, MetricKind = StabilityMetricKind.Power, Timestamp = measRecent });
        ctx.AlarmEvents.AddRange(
            new AlarmEvent { OccurredAt = alarmMid, Level = AlarmLevel.Warning, MeasuredValue = -10, SpecValue = -10, Delta = 0.2 },
            new AlarmEvent { OccurredAt = alarmOld, Level = AlarmLevel.Warning, MeasuredValue = -10, SpecValue = -10, Delta = 0.2 });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task RunCleanup_DeletesExpiredMeasurementsAcrossAllTables_KeepsRecent()
    {
        await SeedAsync();

        await _service.RunCleanupAsync(CancellationToken.None);

        await using var ctx = _db.NewDbContext();
        Assert.Equal(1, await ctx.MeasurementRecords.CountAsync());
        Assert.Equal(1, await ctx.WmMeasurementRecords.CountAsync());
        Assert.Equal(1, await ctx.WbaMeasurementRecords.CountAsync());
        Assert.Equal(1, await ctx.ChannelStabilityRecords.CountAsync());

        Assert.All(await ctx.MeasurementRecords.AsNoTracking().ToListAsync(), r => Assert.True(r.Timestamp > DateTime.Now.AddDays(-30)));
        Assert.All(await ctx.WmMeasurementRecords.AsNoTracking().ToListAsync(), r => Assert.True(r.Timestamp > DateTime.Now.AddDays(-30)));
        Assert.All(await ctx.WbaMeasurementRecords.AsNoTracking().ToListAsync(), r => Assert.True(r.Timestamp > DateTime.Now.AddDays(-30)));
        Assert.All(await ctx.ChannelStabilityRecords.AsNoTracking().ToListAsync(), r => Assert.True(r.Timestamp > DateTime.Now.AddDays(-30)));
    }

    [Fact]
    public async Task RunCleanup_AlarmRetentionIs90Days_Keeps40DayOldAlarm()
    {
        await SeedAsync();

        await _service.RunCleanupAsync(CancellationToken.None);

        await using var ctx = _db.NewDbContext();
        var alarm = Assert.Single(await ctx.AlarmEvents.AsNoTracking().ToListAsync());
        Assert.True(alarm.OccurredAt > DateTime.Now.AddDays(-90), "90 天内的告警应保留");
        Assert.True(alarm.OccurredAt < DateTime.Now.AddDays(-30), "应保留的是 40 天前那条（100 天前那条被删）");
    }

    [Fact]
    public async Task RunCleanup_EmptyDatabase_NoThrowNoVacuumError()
    {
        await _service.RunCleanupAsync(CancellationToken.None);

        await using var ctx = _db.NewDbContext();
        Assert.Equal(0, await ctx.MeasurementRecords.CountAsync());
        Assert.Equal(0, await ctx.WmMeasurementRecords.CountAsync());
        Assert.Equal(0, await ctx.WbaMeasurementRecords.CountAsync());
        Assert.Equal(0, await ctx.AlarmEvents.CountAsync());
    }

    public void Dispose() => _db.Dispose();
}
