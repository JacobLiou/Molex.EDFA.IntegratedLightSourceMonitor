using LightSourceMonitor.Services.Alarm;

namespace LightSourceMonitor.Services.Topology;

/// <summary>
/// 拓扑展示区带：比告警域的 LiveChannelZone 多一档「无数据/陈旧」灰——
/// 数据沉默在拓扑上必须显式可见（监控方法论文档 no-data alarm 原则），而不是沿用旧值。
/// </summary>
public enum TopologyZone
{
    /// <summary>无数据 / 离线 / 陈旧（灰）。</summary>
    None = 0,

    /// <summary>正常（绿，低刺激）。</summary>
    Normal = 1,

    /// <summary>接近阈值 &gt;0.8×（黄）。</summary>
    Approach = 2,

    /// <summary>超限（红 + 闪烁）。</summary>
    Violation = 3
}

/// <summary>拓扑层聚合纯函数（与 UI 解耦，供单元测试）：最坏优先传播与区带换算。</summary>
public static class TopologyProjection
{
    /// <summary>最坏优先：取集合中最严重区带；空集合视为 None。</summary>
    public static TopologyZone WorstZone(IEnumerable<TopologyZone> zones)
        => zones.DefaultIfEmpty(TopologyZone.None).Max();

    /// <summary>单通道区带换算：告警域快照 → 拓扑区带（含陈旧判定）。</summary>
    public static TopologyZone ToZone(ChannelLiveStateSnapshot? state, DateTime now, TimeSpan staleAfter)
    {
        if (state is null || now - state.UpdatedAt > staleAfter)
            return TopologyZone.None;

        return state.Zone switch
        {
            LiveChannelZone.Violation => TopologyZone.Violation,
            LiveChannelZone.Approach => TopologyZone.Approach,
            _ => TopologyZone.Normal
        };
    }

    /// <summary>设备级区带：PD 设备 = 其通道最坏区带；无通道/未知设备按在线性归一。</summary>
    public static TopologyZone DeviceZone(IEnumerable<TopologyZone> channelZones, bool isOnline)
        => isOnline ? WorstZone(channelZones) : TopologyZone.None;
}
