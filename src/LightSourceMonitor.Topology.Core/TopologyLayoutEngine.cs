namespace LightSourceMonitor.Services.Topology;

public enum TopologyLayoutNodeKind
{
    Rack = 0,
    Device = 1,
    Splitter = 2,
    Station = 3
}

public readonly record struct TopologyPoint(double X, double Y);
public readonly record struct TopologyLayoutNode(string Id, double X, double Y, double Width, double Height);
public readonly record struct TopologyAnchorPair(TopologyPoint From, TopologyPoint To, int FromSide, int ToSide);

public sealed record TopologyRackLayout
{
    public double FrameX { get; init; }
    public double FrameY { get; init; }
    public double FrameW { get; init; }
    public double FrameH { get; init; }
    public IReadOnlyDictionary<string, TopologyPoint> Positions { get; init; } =
        new Dictionary<string, TopologyPoint>(StringComparer.OrdinalIgnoreCase);
}

public static class TopologyLayoutEngine
{
    public const double GridSnap = 10;
    public const double RackPad = 16;
    public const double RackHeaderHeight = 34;
    public const double RackChildGap = 10;
    public const double DeviceHeaderHeight = 48;
    public const double DeviceChipRowHeight = 34;

    public static double NodeWidth(TopologyLayoutNodeKind kind) => kind switch
    {
        TopologyLayoutNodeKind.Device => 300,
        TopologyLayoutNodeKind.Splitter => 120,
        TopologyLayoutNodeKind.Station => 150,
        _ => 176
    };

    public static double NodeHeight(TopologyLayoutNodeKind kind, int channelCount = 0) => kind switch
    {
        TopologyLayoutNodeKind.Device => DeviceHeaderHeight + DeviceChipRowHeight * ((Math.Max(0, channelCount) + 7) / 8),
        TopologyLayoutNodeKind.Splitter => 64,
        TopologyLayoutNodeKind.Station => 48,
        _ => 196
    };

    public static TopologyRackLayout LayoutRack(
        string rackId,
        double rackX,
        double rackY,
        IReadOnlyCollection<TopologyLayoutNode> members)
    {
        if (members.Count == 0)
        {
            return new TopologyRackLayout
            {
                FrameX = rackX,
                FrameY = rackY,
                FrameW = 220,
                FrameH = 160
            };
        }

        var slotX = Snap(rackX + RackPad);
        var slotY = Snap(rackY + RackHeaderHeight + RackPad);
        var maxRight = slotX;
        var maxBottom = slotY;
        var positions = new Dictionary<string, TopologyPoint>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in members.OrderBy(member => member.Y).ThenBy(member => member.X))
        {
            positions[member.Id] = new TopologyPoint(slotX, slotY);
            maxRight = Math.Max(maxRight, slotX + member.Width);
            maxBottom = Math.Max(maxBottom, slotY + member.Height);
            slotY = Snap(slotY + member.Height + RackChildGap);
        }

        return new TopologyRackLayout
        {
            FrameX = rackX,
            FrameY = rackY,
            FrameW = Math.Max(220, maxRight + RackPad - rackX),
            FrameH = Math.Max(160, maxBottom + RackPad - rackY),
            Positions = positions
        };
    }

    public static TopologyAnchorPair BestAnchorPair(
        TopologyLayoutNode from,
        TopologyLayoutNode to,
        int pairOrdinal)
    {
        var fromAnchors = GetAnchors(from);
        var toAnchors = GetAnchors(to);
        return fromAnchors
            .SelectMany((source, fromSide) => toAnchors.Select((target, toSide) =>
                new TopologyAnchorPair(source, target, fromSide, toSide)))
            .OrderBy(pair => (pair.From.X - pair.To.X) * (pair.From.X - pair.To.X)
                + (pair.From.Y - pair.To.Y) * (pair.From.Y - pair.To.Y))
            .ElementAt(pairOrdinal % 16);
    }

    public static IReadOnlyList<TopologyPoint> BuildOrthogonalRoute(TopologyAnchorPair pair)
    {
        var fromHorizontal = pair.FromSide <= 1;
        var toHorizontal = pair.ToSide <= 1;
        var points = new List<TopologyPoint> { pair.From };
        if (fromHorizontal && toHorizontal)
        {
            var midX = (pair.From.X + pair.To.X) / 2;
            points.Add(new TopologyPoint(midX, pair.From.Y));
            points.Add(new TopologyPoint(midX, pair.To.Y));
        }
        else if (!fromHorizontal && !toHorizontal)
        {
            var midY = (pair.From.Y + pair.To.Y) / 2;
            points.Add(new TopologyPoint(pair.From.X, midY));
            points.Add(new TopologyPoint(pair.To.X, midY));
        }
        else if (fromHorizontal)
        {
            points.Add(new TopologyPoint(pair.To.X, pair.From.Y));
        }
        else
        {
            points.Add(new TopologyPoint(pair.From.X, pair.To.Y));
        }
        points.Add(pair.To);

        var result = new List<TopologyPoint>();
        foreach (var point in points)
        {
            if (result.Count == 0
                || Math.Abs(result[^1].X - point.X) > 0.01
                || Math.Abs(result[^1].Y - point.Y) > 0.01)
                result.Add(point);
        }
        return result;
    }

    public static double Snap(double value) => Math.Round(value / GridSnap) * GridSnap;

    public static TopologyPoint[] GetAnchors(TopologyLayoutNode node) =>
    [
        new TopologyPoint(node.X, node.Y + node.Height / 2),
        new TopologyPoint(node.X + node.Width, node.Y + node.Height / 2),
        new TopologyPoint(node.X + node.Width / 2, node.Y),
        new TopologyPoint(node.X + node.Width / 2, node.Y + node.Height)
    ];
}
