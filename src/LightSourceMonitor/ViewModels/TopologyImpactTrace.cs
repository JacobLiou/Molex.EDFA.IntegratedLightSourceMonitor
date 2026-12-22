namespace LightSourceMonitor.ViewModels;

/// <summary>
/// 影响面遍历（纯逻辑，供单测）：从某通道出发沿光路下游 BFS，
/// 返回路径上的全部边与节点（回答"这个告警影响哪些工位"）。
/// </summary>
public static class TopologyImpactTrace
{
    public sealed record ImpactPath(IReadOnlyList<TopologyLinkViewModel> Links, IReadOnlyList<TopologyNodeViewModel> Nodes);

    public static ImpactPath TraceDownstream(
        IReadOnlyList<TopologyLinkViewModel> links,
        TopologyChannelChipViewModel sourceChip)
    {
        var visitedLinks = new List<TopologyLinkViewModel>();
        var visitedNodes = new HashSet<TopologyNodeViewModel>();
        var seenLinks = new HashSet<TopologyLinkViewModel>();

        // 通道源边：从该 chip 出发的所有边
        var frontier = links.Where(l => ReferenceEquals(l.FromChip, sourceChip)).ToList();
        while (frontier.Count > 0)
        {
            var next = new List<TopologyLinkViewModel>();
            foreach (var link in frontier)
            {
                if (!seenLinks.Add(link))
                    continue;
                visitedLinks.Add(link);

                if (visitedNodes.Add(link.ToNode))
                {
                    // 该节点的出边（节点源边，如 分光器→工位）继续下游
                    next.AddRange(links.Where(l => ReferenceEquals(l.FromNode, link.ToNode) && l.FromChip is null));
                }
            }
            frontier = next;
        }

        return new ImpactPath(visitedLinks, visitedNodes.ToList());
    }
}
