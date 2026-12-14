using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Trend;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

/// <summary>趋势查询（WM 按路 / WBA 按设备）与 30 天数据清理。</summary>
public class TrendServiceQueryTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly TrendService _service;

    private static readonly DateTime BaseTime = new(2026, 12, 14, 0, 0, 0);

    public TrendServiceQueryTests()
    {
        _service = new TrendService(_db.Services);
    }

    private async Task SeedWmAsync(string deviceId, int channelIndex, int count, bool isValid = true)
    {
        var records = Enumerable.Range(0, count).Select(i => new WmMeasurementRecord
        {
            Timestamp = BaseTime.AddMinutes(i),
            QueryDeviceId = deviceId,
            ChannelIndex = channelIndex,
            WavelengthNm = 1310 + 0.001 * i,
            WmPowerDbm = isValid ? -8.5 : null,
            IsValid = isValid
        }).ToList();

        await using var ctx = _db.NewDbContext();
        ctx.WmMeasurementRecords.AddRange(records);
        await ctx.SaveChangesAsync();
    }

    private async Task SeedWbaAsync(string deviceSn, int count, DateTime? start = null)
    {
        var records = Enumerable.Range(0, count).Select(i => new WbaMeasurementRecord
        {
            Timestamp = (start ?? BaseTime).AddMinutes(i),
            DeviceSN = deviceSn,
            Temperature0 = 31, Temperature1 = 32, Temperature2 = 33, Temperature3 = 34,
            Voltage0 = 3.2, Voltage1 = 3.3, Voltage2 = 3.4, Voltage3 = 3.5,
            AtmospherePressure = 101.25
        }).ToList();

        await using var ctx = _db.NewDbContext();
        ctx.WbaMeasurementRecords.AddRange(records);
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task WmTrend_FiltersByDeviceChannelAndValidity()
    {
        await SeedWmAsync("DEV1", 0, 10);
        await SeedWmAsync("DEV1", 1, 10);
        await SeedWmAsync("DEV1", 2, 10, isValid: false); // 无效读数
        await SeedWmAsync("DEV2", 0, 10);                  // 其他设备

        var result = await _service.GetWmTrendByChannelsAsync("DEV1", new[] { 0, 1 },
            BaseTime.AddDays(-1), BaseTime.AddDays(1));

        Assert.Equal(new[] { 0, 1 }, result.Keys.OrderBy(k => k).ToArray());
        Assert.Equal(10, result[0].Count);
        Assert.Equal(10, result[1].Count);
        Assert.All(result[0], r => Assert.True(r.IsValid));
    }

    [Fact]
    public async Task WmTrend_EmptyChannelList_ReturnsAllChannelsOfDevice()
    {
        await SeedWmAsync("DEV1", 0, 5);
        await SeedWmAsync("DEV1", 3, 5);

        var result = await _service.GetWmTrendByChannelsAsync("DEV1", Array.Empty<int>(),
            BaseTime.AddDays(-1), BaseTime.AddDays(1));

        Assert.Equal(new[] { 0, 3 }, result.Keys.OrderBy(k => k).ToArray());
    }

    [Fact]
    public async Task WmTrend_DownsamplesPerSeries()
    {
        await SeedWmAsync("DEV1", 0, 300);
        await SeedWmAsync("DEV1", 1, 300);

        var result = await _service.GetWmTrendByChannelsAsync("DEV1", new[] { 0, 1 },
            BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPointsPerSeries: 50);

        Assert.Equal(50, result[0].Count);
        Assert.Equal(50, result[1].Count);
    }

    [Fact]
    public async Task WbaTrend_MatchesDeviceSnCaseInsensitively()
    {
        await SeedWbaAsync("wba-001", 20); // 库里小写，查询用大写

        var result = await _service.GetWbaTrendByDevicesAsync(new[] { "WBA-001" },
            BaseTime.AddDays(-1), BaseTime.AddDays(1));

        Assert.Equal(20, result["WBA-001"].Count);
    }

    [Fact]
    public async Task WbaTrend_EmptyDeviceList_ReturnsEmpty()
    {
        await SeedWbaAsync("WBA-001", 5);

        var result = await _service.GetWbaTrendByDevicesAsync(Array.Empty<string>(),
            BaseTime.AddDays(-1), BaseTime.AddDays(1));

        Assert.Empty(result);
    }

    [Fact]
    public async Task WbaTrend_UnknownSn_NotInResult()
    {
        await SeedWbaAsync("WBA-001", 5);

        var result = await _service.GetWbaTrendByDevicesAsync(new[] { "WBA-999" },
            BaseTime.AddDays(-1), BaseTime.AddDays(1));

        Assert.Empty(result);
    }

    [Fact]
    public async Task WbaTrend_DownsamplesPerDevice()
    {
        await SeedWbaAsync("WBA-001", 200);

        var result = await _service.GetWbaTrendByDevicesAsync(new[] { "WBA-001" },
            BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPointsPerDevice: 30);

        Assert.Equal(30, result["WBA-001"].Count);
    }

    [Fact]
    public async Task CleanupOldData_DeletesOldKeepsNew_AcrossAllTables()
    {
        var now = DateTime.Now;
        var old = now.AddDays(-40);
        var recent = now.AddDays(-1);

        await using (var ctx = _db.NewDbContext())
        {
            ctx.MeasurementRecords.AddRange(
                new MeasurementRecord { ChannelId = 1, Timestamp = old, Power = -10, Wavelength = 1550 },
                new MeasurementRecord { ChannelId = 1, Timestamp = recent, Power = -10, Wavelength = 1550 });
            ctx.WmMeasurementRecords.AddRange(
                new WmMeasurementRecord { Timestamp = old, QueryDeviceId = "D", ChannelIndex = 0, WavelengthNm = 1310, IsValid = true },
                new WmMeasurementRecord { Timestamp = recent, QueryDeviceId = "D", ChannelIndex = 0, WavelengthNm = 1310, IsValid = true });
            ctx.WbaMeasurementRecords.AddRange(
                new WbaMeasurementRecord { Timestamp = old, DeviceSN = "W", Temperature0 = 1, Temperature1 = 1, Temperature2 = 1, Temperature3 = 1, Voltage0 = 1, Voltage1 = 1, Voltage2 = 1, Voltage3 = 1, AtmospherePressure = 100 },
                new WbaMeasurementRecord { Timestamp = recent, DeviceSN = "W", Temperature0 = 1, Temperature1 = 1, Temperature2 = 1, Temperature3 = 1, Voltage0 = 1, Voltage1 = 1, Voltage2 = 1, Voltage3 = 1, AtmospherePressure = 100 });
            await ctx.SaveChangesAsync();
        }

        await _service.CleanupOldDataAsync(retentionDays: 30);

        await using (var ctx = _db.NewDbContext())
        {
            Assert.Equal(1, await ctx.MeasurementRecords.CountAsync());
            Assert.Equal(1, await ctx.WmMeasurementRecords.CountAsync());
            Assert.Equal(1, await ctx.WbaMeasurementRecords.CountAsync());

            Assert.Equal(recent, Assert.Single(ctx.MeasurementRecords.AsNoTracking()).Timestamp);
            Assert.Equal(recent, Assert.Single(ctx.WmMeasurementRecords.AsNoTracking()).Timestamp);
            Assert.Equal(recent, Assert.Single(ctx.WbaMeasurementRecords.AsNoTracking()).Timestamp);
        }
    }

    public void Dispose() => _db.Dispose();
}
