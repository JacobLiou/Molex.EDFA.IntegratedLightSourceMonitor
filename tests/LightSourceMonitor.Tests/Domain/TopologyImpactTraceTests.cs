using System.Collections.ObjectModel;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Topology;
using LightSourceMonitor.ViewModels;
using Xunit;
using TopologyZone = LightSourceMonitor.Services.Topology.TopologyZone;

namespace LightSourceMonitor.Tests.Domain;

/// <summary>
/// 影响面遍历（C1）：从告警通道沿光路下游 BFS，回答"这个告警影响哪些工位"。
/// </summary>
public class TopologyImpactTraceTests
{
    private static TopologyNodeViewModel Node(string id, TopologyNodeKind kind) => new()
    {
        Id = id,
        Kind = kind,
        Label = id
    };

    private static TopologyChannelChipViewModel Chip(int channelId, TopologyNodeViewModel device) => new()
    {
        ChannelId = channelId,
        ChannelName = $"CH{channelId}",
        Device = device
    };

    [Fact]
    public void Trace_SimpleChain_ReachesStations()
    {
        var device = Node("dev", TopologyNodeKind.Device);
        var splitter = Node("split", TopologyNodeKind.Splitter);
        var stationA = Node("station-a", TopologyNodeKind.Station);
        var stationB = Node("station-b", TopologyNodeKind.Station);
        var chip = Chip(1, device);

        var links = new Collection<TopologyLinkViewModel>
        {
            new() { FromChip = chip, FromNode = device, ToNode = splitter },
            new() { FromNode = splitter, ToNode = stationA },
            new() { FromNode = splitter, ToNode = stationB }
        };

        var path = TopologyImpactTrace.TraceDownstream(links, chip);

        Assert.Equal(3, path.Links.Count);
        Assert.Contains(splitter, path.Nodes);
        Assert.Contains(stationA, path.Nodes);
        Assert.Contains(stationB, path.Nodes);
    }

    [Fact]
    public void Trace_NoDownstream_ReturnsEmpty()
    {
        var device = Node("dev", TopologyNodeKind.Device);
        var otherDevice = Node("dev2", TopologyNodeKind.Device);
        var chip = Chip(1, device);
        var otherChip = Chip(2, otherDevice);

        var links = new Collection<TopologyLinkViewModel>
        {
            new() { FromChip = otherChip, FromNode = otherDevice, ToNode = Node("s", TopologyNodeKind.Station) }
        };

        var path = TopologyImpactTrace.TraceDownstream(links, chip);

        Assert.Empty(path.Links);
        Assert.Empty(path.Nodes);
    }

    [Fact]
    public void Trace_Diamond_DoesNotDuplicate()
    {
        // 分光器 → 工位 A + 工位 B → 汇聚到同一分光器 2 → 工位 C（环）：visited 防重入
        var device = Node("dev", TopologyNodeKind.Device);
        var s1 = Node("s1", TopologyNodeKind.Splitter);
        var s2 = Node("s2", TopologyNodeKind.Splitter);
        var stationC = Node("station-c", TopologyNodeKind.Station);
        var chip = Chip(1, device);

        var links = new Collection<TopologyLinkViewModel>
        {
            new() { FromChip = chip, FromNode = device, ToNode = s1 },
            new() { FromNode = s1, ToNode = s2 },
            new() { FromNode = s2, ToNode = s1 }, // 回边（防御性：配置不应出现，但不得死循环）
            new() { FromNode = s2, ToNode = stationC }
        };

        var path = TopologyImpactTrace.TraceDownstream(links, chip);

        Assert.Contains(stationC, path.Nodes);
        Assert.Equal(4, path.Links.Count);
    }
}
