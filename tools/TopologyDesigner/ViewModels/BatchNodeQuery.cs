namespace TopologyDesigner.ViewModels;

public enum BatchTargetSortMode
{
    Name,
    Canvas,
    Manual
}

public static class BatchNodeQuery
{
    public static bool Matches(DesignerNodeViewModel node, string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
            return true;
        var fields = new[] { node.DeviceSn ?? "", node.Label ?? "", node.Id ?? "", node.TypeBadge ?? "" };
        return searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(term => fields.Any(field => field.Contains(term, StringComparison.OrdinalIgnoreCase)));
    }

    public static IReadOnlyList<DesignerNodeViewModel> OrderTargets(
        IEnumerable<DesignerNodeViewModel> nodes,
        BatchTargetSortMode mode) => mode switch
        {
            BatchTargetSortMode.Name => nodes
                .OrderBy(n => n.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            BatchTargetSortMode.Canvas => nodes
                .OrderBy(n => n.Y)
                .ThenBy(n => n.X)
                .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            _ => nodes.ToList()
        };
}
