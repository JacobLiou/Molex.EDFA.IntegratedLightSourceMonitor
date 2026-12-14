using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Trend;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MeasurementRecord = LightSourceMonitor.Models.MeasurementRecord;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// LTTB 降采样（README 点名优先覆盖项）：点数控制、首尾保留、有序性、形状（尖峰）保持。
/// 通过 TrendService 公开 API 驱动（私有 LttbDownsample 不直接测试）。
/// </summary>
public class TrendServiceLttbTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly TrendService _service;

    private static readonly DateTime BaseTime = new(2026, 12, 14, 0, 0, 0);

    public TrendServiceLttbTests()
    {
        _service = new TrendService(_db.Services);
    }

    private async Task<List<MeasurementRecord>> SeedAsync(int count, int channelId = 7,
        Func<int, double>? power = null)
    {
        var records = Enumerable.Range(0, count).Select(i => new MeasurementRecord
        {
            ChannelId = channelId,
            Timestamp = BaseTime.AddMinutes(i),
            Power = power != null ? power(i) : -10.0 + 0.01 * Math.Sin(i),
            Wavelength = 1550
        }).ToList();

        await using var ctx = _db.NewDbContext();
        ctx.MeasurementRecords.AddRange(records);
        await ctx.SaveChangesAsync();
        return records;
    }

    [Fact]
    public async Task FewerPointsThanMax_ReturnsAllUnsampled()
    {
        var seeded = await SeedAsync(50);

        var result = await _service.GetTrendDataAsync(7, BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPoints: 2000);

        Assert.Equal(50, result.Count);
        Assert.All(seeded.Zip(result), pair => Assert.Equal(pair.First.Timestamp, pair.Second.Timestamp));
    }

    [Fact]
    public async Task MorePointsThanMax_ReturnsExactlyMaxPoints()
    {
        await SeedAsync(500);

        var result = await _service.GetTrendDataAsync(7, BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPoints: 100);

        Assert.Equal(100, result.Count);
    }

    [Fact]
    public async Task Downsample_PreservesFirstAndLastPoints()
    {
        await SeedAsync(500);

        var result = await _service.GetTrendDataAsync(7, BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPoints: 100);

        Assert.Equal(BaseTime, result[0].Timestamp);
        Assert.Equal(BaseTime.AddMinutes(499), result[^1].Timestamp);
    }

    [Fact]
    public async Task Downsample_KeepsTimestampsAscending()
    {
        await SeedAsync(300);

        var result = await _service.GetTrendDataAsync(7, BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPoints: 30);

        var timestamps = result.Select(r => r.Timestamp.Ticks).ToList();
        Assert.Equal(timestamps.OrderBy(t => t), timestamps);
    }

    [Fact]
    public async Task Downsample_PreservesShape_ExtremeSpikeSurvives()
    {
        // 基线平稳 + 中间一个极端尖峰：LTTB 应保留尖峰点（可视化形状保持）
        var seeded = await SeedAsync(400, power: i => i == 200 ? -5.0 : -10.0);

        var result = await _service.GetTrendDataAsync(7, BaseTime.AddDays(-1), BaseTime.AddDays(1), maxPoints: 40);

        Assert.Equal(40, result.Count);
        Assert.Contains(result, r => Math.Abs(r.Power - (-5.0)) < 1e-9);
        // 平稳段大量存在，采样后不应只有尖峰
        Assert.Contains(result, r => Math.Abs(r.Power - (-10.0)) < 1e-9);
    }

    [Fact]
    public async Task MultiChannelOverload_MergesAndSortsByTime()
    {
        await SeedAsync(20, channelId: 1);
        await SeedAsync(20, channelId: 2);

        var result = await _service.GetTrendDataAsync(new[] { 1, 2 }, BaseTime.AddDays(-1), BaseTime.AddDays(1), 2000);

        Assert.Equal(40, result.Count);
        var timestamps = result.Select(r => r.Timestamp.Ticks).ToList();
        Assert.Equal(timestamps.OrderBy(t => t), timestamps);
    }

    [Fact]
    public async Task TimeWindow_FiltersRecords()
    {
        await SeedAsync(100);

        var result = await _service.GetTrendDataAsync(7, BaseTime.AddMinutes(10), BaseTime.AddMinutes(20), 2000);

        Assert.Equal(11, result.Count); // [10, 20] 分钟闭区间
    }

    public void Dispose() => _db.Dispose();
}
