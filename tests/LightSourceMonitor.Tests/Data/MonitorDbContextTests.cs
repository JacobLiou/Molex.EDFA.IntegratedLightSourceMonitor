using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LightSourceMonitor.Tests.Data;

public class MonitorDbContextTests : IDisposable
{
    private readonly SqliteTestDb _db = new();

    [Fact]
    public void EnsureCreated_CreatesAllTablesAndIndexes()
    {
        using var ctx = _db.NewDbContext();

        var tables = ctx.Database
            .SqlQueryRaw<string>("SELECT name AS [Value] FROM sqlite_master WHERE type = 'table' ORDER BY name")
            .ToList();

        Assert.Contains("MeasurementRecords", tables);
        Assert.Contains("WmMeasurementRecords", tables);
        Assert.Contains("WbaMeasurementRecords", tables);
        Assert.Contains("AlarmEvents", tables);

        var indexes = ctx.Database
            .SqlQueryRaw<string>("SELECT name AS [Value] FROM sqlite_master WHERE type = 'index' ORDER BY name")
            .ToList();

        Assert.Contains("IX_MeasurementRecords_ChannelId_Timestamp", indexes);
        Assert.Contains("IX_MeasurementRecords_IsSyncedToTms", indexes);
        Assert.Contains("IX_WmMeasurementRecords_QueryDeviceId_ChannelIndex_Timestamp", indexes);
        Assert.Contains("IX_WbaMeasurementRecords_DeviceSN_Timestamp", indexes);
        Assert.Contains("IX_AlarmEvents_ChannelId_OccurredAt", indexes);
    }

    [Fact]
    public async Task MeasurementRecords_RoundTrip()
    {
        var record = new MeasurementRecord
        {
            ChannelId = 42, Timestamp = new DateTime(2026, 12, 14, 10, 0, 0), Power = -9.87, Wavelength = 1550.123
        };

        await using (var ctx = _db.NewDbContext())
        {
            ctx.MeasurementRecords.Add(record);
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.NewDbContext())
        {
            var loaded = Assert.Single(await ctx.MeasurementRecords.ToListAsync());

            Assert.Equal(42, loaded.ChannelId);
            Assert.Equal(record.Timestamp, loaded.Timestamp);
            Assert.Equal(-9.87, loaded.Power);
            Assert.Equal(1550.123, loaded.Wavelength);
            Assert.False(loaded.IsSyncedToTms);
        }
    }

    [Fact]
    public async Task AlarmEvents_RoundTrip()
    {
        var alarm = new AlarmEvent
        {
            ChannelId = -900_005, OccurredAt = DateTime.Now, AlarmType = AlarmType.WavelengthDrift,
            Level = AlarmLevel.Critical, MeasuredValue = 1550.2, SpecValue = 1550.0, Delta = 0.2, EmailSent = true
        };

        await using (var ctx = _db.NewDbContext())
        {
            ctx.AlarmEvents.Add(alarm);
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.NewDbContext())
        {
            var loaded = Assert.Single(await ctx.AlarmEvents.ToListAsync());

            Assert.Equal(AlarmType.WavelengthDrift, loaded.AlarmType);
            Assert.Equal(AlarmLevel.Critical, loaded.Level);
            Assert.True(loaded.EmailSent);
            Assert.Null(loaded.ResolvedAt);
        }
    }

    [Fact]
    public async Task WmAndWbaMeasurementRecords_RoundTrip()
    {
        await using (var ctx = _db.NewDbContext())
        {
            ctx.WmMeasurementRecords.Add(new WmMeasurementRecord
            {
                Timestamp = DateTime.Now, QueryDeviceId = "WM-DEV", ChannelIndex = 3,
                WavelengthNm = 1310.55, WmPowerDbm = -8.5, IsValid = true
            });
            ctx.WbaMeasurementRecords.Add(new WbaMeasurementRecord
            {
                Timestamp = DateTime.Now, DeviceSN = "WBA-001",
                Temperature0 = 31.5, Temperature1 = 32.5, Temperature2 = 33.5, Temperature3 = 34.5,
                Voltage0 = 3.2, Voltage1 = 3.3, Voltage2 = 3.4, Voltage3 = 3.5,
                AtmospherePressure = 101.25
            });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.NewDbContext())
        {
            var wm = Assert.Single(await ctx.WmMeasurementRecords.ToListAsync());
            Assert.Equal("WM-DEV", wm.QueryDeviceId);
            Assert.Equal(3, wm.ChannelIndex);
            Assert.True(wm.IsValid);
            Assert.Equal(-8.5, wm.WmPowerDbm);

            var wba = Assert.Single(await ctx.WbaMeasurementRecords.ToListAsync());
            Assert.Equal("WBA-001", wba.DeviceSN);
            Assert.Equal(31.5, wba.Temperature0);
            Assert.Equal(101.25, wba.AtmospherePressure);
        }
    }

    public void Dispose() => _db.Dispose();
}
