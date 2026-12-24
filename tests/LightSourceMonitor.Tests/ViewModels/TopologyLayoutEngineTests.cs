using LightSourceMonitor.Services.Topology;
using RuntimeKind = LightSourceMonitor.Models.TopologyNodeKind;
using DesignerKind = TopologyDesigner.Contract.TopologyNodeKind;
using RuntimeVm = LightSourceMonitor.ViewModels;
using DesignerVm = TopologyDesigner.ViewModels;
using Xunit;

namespace LightSourceMonitor.Tests.ViewModels;

public class TopologyLayoutEngineTests
{
    [Fact]
    public void NodeSizes_UseChannelRowsForBothApplications()
    {
        Assert.Equal(88, TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Device, 8));
        Assert.Equal(118, TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Device, 9));
        Assert.Equal(64, TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Splitter));
        Assert.Equal(48, TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Station));
        Assert.Equal(300, TopologyLayoutEngine.NodeWidth(TopologyLayoutNodeKind.Device));
    }

    [Fact]
    public void RackLayout_MultipleDevicesIsDeterministicAndIdempotent()
    {
        var members = new[]
        {
            new TopologyLayoutNode("dev-b", 200, 300, 300, 82),
            new TopologyLayoutNode("dev-a", 180, 200, 300, 82)
        };
        var first = TopologyLayoutEngine.LayoutRack("rack-1", 100, 100, members);
        var second = TopologyLayoutEngine.LayoutRack("rack-1", 100, 100,
            members.Select(member => member with { X = first.Positions[member.Id].X, Y = first.Positions[member.Id].Y }).ToList());

        Assert.Equal(new TopologyPoint(120, 150), first.Positions["dev-a"]);
        Assert.Equal(new TopologyPoint(120, 240), first.Positions["dev-b"]);
        Assert.Equal(100, first.FrameX);
        Assert.Equal(100, first.FrameY);
        Assert.Equal(336, first.FrameW);
        Assert.Equal(238, first.FrameH);
        Assert.Equal(first.Positions, second.Positions);
        Assert.Equal(first.FrameH, second.FrameH);
    }

    [Fact]
    public void EmptyRack_UsesSharedMinimumFrame()
    {
        var layout = TopologyLayoutEngine.LayoutRack("empty", 40, 60, []);

        Assert.Equal(40, layout.FrameX);
        Assert.Equal(60, layout.FrameY);
        Assert.Equal(220, layout.FrameW);
        Assert.Equal(160, layout.FrameH);
    }

    [Fact]
    public void TwoDeviceRack_UsesActualDeviceTemplateHeights()
    {
        var members = new[]
        {
            new TopologyLayoutNode("dev-pd", 36, 272, 300,
                TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Device, 8)),
            new TopologyLayoutNode("dev-wba", 36, 368, 300,
                TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Device, 0))
        };

        var layout = TopologyLayoutEngine.LayoutRack("rack-b1", 20, 236, members);

        Assert.Equal(new TopologyPoint(40, 290), layout.Positions["dev-pd"]);
        Assert.Equal(new TopologyPoint(40, 390), layout.Positions["dev-wba"]);
        Assert.Equal(336, layout.FrameW);
        Assert.Equal(228, layout.FrameH);
    }

    [Fact]
    public void Route_UsesSharedAnchorsAndOrthogonalMidpoints()
    {
        var from = new TopologyLayoutNode("from", 0, 0, 300, 82);
        var to = new TopologyLayoutNode("to", 500, 200, 120, 64);
        var pair = TopologyLayoutEngine.BestAnchorPair(from, to, 0);
        var route = TopologyLayoutEngine.BuildOrthogonalRoute(pair);

        Assert.Equal(new TopologyPoint(300, 41), pair.From);
        Assert.Equal(new TopologyPoint(500, 232), pair.To);
        Assert.Equal(4, route.Count);
        Assert.Equal(new TopologyPoint(400, 41), route[1]);
        Assert.Equal(new TopologyPoint(400, 232), route[2]);
        Assert.NotEqual(pair, TopologyLayoutEngine.BestAnchorPair(from, to, 1));
    }

    [Fact]
    public void RuntimeAndDesignerNodesAndRoutes_AreNumericallyIdentical()
    {
        var runtimeFrom = new RuntimeVm.TopologyNodeViewModel { Id = "dev-a", Kind = RuntimeKind.Device, X = 0, Y = 0 };
        var runtimeTo = new RuntimeVm.TopologyNodeViewModel { Id = "station-a", Kind = RuntimeKind.Station, X = 500, Y = 200 };
        for (var i = 0; i < 8; i++) runtimeFrom.Channels.Add(new RuntimeVm.TopologyChannelChipViewModel());
        var designerFrom = new DesignerVm.DesignerNodeViewModel(new())
        {
            Id = "dev-a", Kind = DesignerKind.Device, X = 0, Y = 0, ChannelCount = 8
        };
        var designerTo = new DesignerVm.DesignerNodeViewModel(new())
        {
            Id = "station-a", Kind = DesignerKind.Station, X = 500, Y = 200
        };
        var runtimeLink = new RuntimeVm.TopologyLinkViewModel { FromNode = runtimeFrom, ToNode = runtimeTo };
        var designerLink = new DesignerVm.DesignerLinkViewModel { FromNode = designerFrom, ToNode = designerTo };

        Assert.Equal(runtimeFrom.Width, designerFrom.Width);
        Assert.Equal(runtimeFrom.Height, designerFrom.Height);
        Assert.Equal(runtimeTo.Height, designerTo.Height);
        var runtimeRoute = runtimeLink.RawRoutePoints;
        var designerRoute = designerLink.RoutePoints;
        Assert.Equal(runtimeRoute.Count, designerRoute.Count);
        for (var i = 0; i < runtimeRoute.Count; i++)
        {
            Assert.Equal(runtimeRoute[i].X, designerRoute[i].X);
            Assert.Equal(runtimeRoute[i].Y, designerRoute[i].Y);
        }
    }
}
