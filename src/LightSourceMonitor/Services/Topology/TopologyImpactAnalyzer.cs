using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Topology;

public sealed record TopologyImpactInfo(string RackName, IReadOnlyList<string> Stations);

public static class TopologyImpactAnalyzer
{
    public static TopologyImpactInfo Analyze(TopologySettings settings, string deviceSn, int channelIndex)
    {
        var nodes = settings.Nodes;
        var device = nodes.FirstOrDefault(node => node.Kind == TopologyNodeKind.Device
            && string.Equals(node.DeviceSn, deviceSn, StringComparison.OrdinalIgnoreCase));
        var rack = device == null || string.IsNullOrWhiteSpace(device.ContainerId)
            ? ""
            : nodes.FirstOrDefault(node => node.Kind == TopologyNodeKind.Rack
                && string.Equals(node.Id, device.ContainerId, StringComparison.OrdinalIgnoreCase))?.Label ?? "";

        var startLinks = settings.Links.Where(link =>
            string.Equals(link.FromDeviceSn, deviceSn, StringComparison.OrdinalIgnoreCase)
            && link.FromChannelIndex == channelIndex).ToList();
        var bySource = settings.Links.Where(link => !string.IsNullOrWhiteSpace(link.FromNodeId))
            .GroupBy(link => link.FromNodeId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        var stations = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var frontier = new Queue<string>(startLinks.Select(link => link.ToNodeId));

        while (frontier.Count > 0)
        {
            var nodeId = frontier.Dequeue();
            if (!visited.Add(nodeId)) continue;
            var node = nodes.FirstOrDefault(item => string.Equals(item.Id, nodeId, StringComparison.OrdinalIgnoreCase));
            if (node == null) continue;
            if (node.Kind == TopologyNodeKind.Station)
                stations.Add(node.Label);
            if (bySource.TryGetValue(nodeId, out var links))
                foreach (var link in links)
                    frontier.Enqueue(link.ToNodeId);
        }

        return new TopologyImpactInfo(rack, stations.ToList());
    }
}
