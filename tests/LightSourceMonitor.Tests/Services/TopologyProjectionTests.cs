using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Topology;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// 拓扑聚合纯函数：最坏优先传播（通道 → 设备 → 机柜）与陈旧换算（no-data 显式灰显）。
/// </summary>
public class TopologyProjectionTests
{
    [Fact]
    public void WorstZone_Empty_IsNone()
    {
        Assert.Equal(TopologyZone.None, TopologyProjection.WorstZone(Array.Empty<TopologyZone>()));
    }

    [Fact]
    public void WorstZone_Mixed_PicksMostSevere()
    {
        Assert.Equal(TopologyZone.Violation,
            TopologyProjection.WorstZone([TopologyZone.Normal, TopologyZone.Violation, TopologyZone.Approach]));
        Assert.Equal(TopologyZone.Approach,
            TopologyProjection.WorstZone([TopologyZone.None, TopologyZone.Normal, TopologyZone.Approach]));
        Assert.Equal(TopologyZone.Normal,
            TopologyProjection.WorstZone([TopologyZone.None, TopologyZone.Normal]));
    }

    [Fact]
    public void ToZone_NullOrStale_IsNone()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0);
        var staleAfter = TimeSpan.FromMinutes(15);

        Assert.Equal(TopologyZone.None, TopologyProjection.ToZone(null, now, staleAfter));
        Assert.Equal(TopologyZone.None,
            TopologyProjection.ToZone(new ChannelLiveStateSnapshot(LiveChannelZone.Violation, AlarmLevel.Critical, now - TimeSpan.FromMinutes(16)), now, staleAfter));
    }

    [Fact]
    public void ToZone_Fresh_MapsZones()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0);
        var staleAfter = TimeSpan.FromMinutes(15);

        Assert.Equal(TopologyZone.Normal,
            TopologyProjection.ToZone(new ChannelLiveStateSnapshot(LiveChannelZone.Normal, AlarmLevel.Warning, now - TimeSpan.FromMinutes(14)), now, staleAfter));
        Assert.Equal(TopologyZone.Approach,
            TopologyProjection.ToZone(new ChannelLiveStateSnapshot(LiveChannelZone.Approach, AlarmLevel.Warning, now), now, staleAfter));
        Assert.Equal(TopologyZone.Violation,
            TopologyProjection.ToZone(new ChannelLiveStateSnapshot(LiveChannelZone.Violation, AlarmLevel.Critical, now), now, staleAfter));
    }

    [Fact]
    public void DeviceZone_Offline_IsNone_EvenIfChannelsViolate()
    {
        Assert.Equal(TopologyZone.None,
            TopologyProjection.DeviceZone([TopologyZone.Violation], isOnline: false));
    }

    [Fact]
    public void DeviceZone_Online_WorstOfChannels()
    {
        Assert.Equal(TopologyZone.Violation,
            TopologyProjection.DeviceZone([TopologyZone.Normal, TopologyZone.Violation], isOnline: true));
        // 无通道设备（WBA）：在线即正常区
        Assert.Equal(TopologyZone.None,
            TopologyProjection.DeviceZone(Array.Empty<TopologyZone>(), isOnline: true));
    }
}
