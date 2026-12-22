using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

/// <summary>
/// 场站设计器（B2）：编辑模型构建/导出 round-trip、增删、连线状态机、校验阻止保存、保存回调热重建。
/// </summary>
public class TopologyEditorViewModelTests
{
    private static DriverSettings MakeDriver(params string[] pdSns)
    {
        var driver = new DriverSettings();
        var idx = 0;
        foreach (var sn in pdSns)
        {
            driver.Devices.Add(new PdDeviceSettings
            {
                DeviceSN = sn,
                UsbAddress = "SIM",
                Enabled = true,
                Channels =
                [
                    new PdChannelSettings { ChannelIndex = idx, ChannelName = $"CH{idx + 1}", IsEnabled = true },
                    new PdChannelSettings { ChannelIndex = idx + 1, ChannelName = $"CH{idx + 2}", IsEnabled = true }
                ]
            });
            idx += 2;
        }
        return driver;
    }

    private static TopologySettings MakeSource() => new()
    {
        SiteName = "S",
        Nodes =
        [
            new TopologyNodeSettings { Id = "dev-1", Kind = TopologyNodeKind.Device, X = 10, Y = 10, DeviceSn = "PD-001", Label = "PD" },
            new TopologyNodeSettings { Id = "split-1", Kind = TopologyNodeKind.Splitter, X = 400, Y = 100, PortCount = 8 },
            new TopologyNodeSettings { Id = "station-1", Kind = TopologyNodeKind.Station, X = 800, Y = 60 }
        ],
        Links =
        [
            new TopologyLinkSettings { FromDeviceSn = "PD-001", FromChannelIndex = 0, ToNodeId = "split-1" },
            new TopologyLinkSettings { FromNodeId = "split-1", ToNodeId = "station-1" }
        ]
    };

    private static ViewModels.TopologyEditorViewModel MakeEditor(
        out FakeRuntimeJsonConfigService config,
        TopologySettings? source = null,
        string[]? pdSns = null)
    {
        config = new FakeRuntimeJsonConfigService();
        var driver = MakeDriver(pdSns ?? ["PD-001"]);
        var channelCountBySn = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["PD-001"] = 2
        };
        var channels = new List<LaserChannel>
        {
            new() { Id = 11, DeviceSN = "PD-001", ChannelIndex = 0, ChannelName = "CH1", IsEnabled = true },
            new() { Id = 12, DeviceSN = "PD-001", ChannelIndex = 1, ChannelName = "CH2", IsEnabled = true }
        };
        var catalog = new FakeChannelCatalog(channels.ToArray());
        return new ViewModels.TopologyEditorViewModel(
            source ?? MakeSource(),
            Options.Create(driver),
            catalog,
            config,
            _ => { },
            () => { });
    }

    [Fact]
    public void Build_RoundTrip_PreservesNodesAndLinks()
    {
        var editor = MakeEditor(out _);

        Assert.Equal(3, editor.Nodes.Count);
        Assert.Equal(2, editor.Links.Count);

        var exported = editor.ExportSettings();

        Assert.Equal(3, exported.Nodes.Count);
        Assert.Equal(2, exported.Links.Count);
        Assert.Equal("PD-001", exported.Links[0].FromDeviceSn);
        Assert.Equal(0, exported.Links[0].FromChannelIndex);
        Assert.Equal("split-1", exported.Links[0].ToNodeId);
        Assert.Equal("split-1", exported.Links[1].FromNodeId);
    }

    [Fact]
    public void AddNode_IncreasesNodesAndSelects()
    {
        var editor = MakeEditor(out _);
        var before = editor.Nodes.Count;

        editor.AddNodeCommand.Execute("Station");

        Assert.Equal(before + 1, editor.Nodes.Count);
        Assert.NotNull(editor.SelectedNode);
        Assert.Equal(TopologyNodeKind.Station, editor.SelectedNode.Kind);
    }

    [Fact]
    public void DeleteNode_RemovesAttachedLinks()
    {
        var editor = MakeEditor(out _);
        var device = editor.Nodes.First(n => n.Id == "dev-1");
        editor.SelectedNode = device;

        editor.DeleteSelectionCommand.Execute(null);

        Assert.DoesNotContain(device, editor.Nodes);
        // 通道源边（dev-1→split-1）被级联删除；split-1→station-1 不引用 dev-1，保留
        Assert.Single(editor.Links);
        Assert.Equal("split-1", editor.Links[0].FromNode.Id);
    }

    [Fact]
    public void LinkStateMachine_DeviceSourceRequiresChannelThenTarget()
    {
        var editor = MakeEditor(out _);
        var device = editor.Nodes.First(n => n.Id == "dev-1");
        var station = editor.Nodes.First(n => n.Id == "station-1");

        editor.ToggleLinkModeCommand.Execute(null);
        Assert.True(editor.IsLinkMode);

        // 点设备 → 通道选择面板出现（2 通道）
        editor.NodeClickCommand.Execute(device);
        Assert.True(editor.IsChooseChannelVisible);
        Assert.Equal(2, editor.LinkCandidateChannels.Count);

        // 选 CH1 → 源确定
        editor.ChooseLinkChannelCommand.Execute("CH1");
        Assert.False(editor.IsChooseChannelVisible);
        Assert.True(device.IsLinkSource);

        // 点目标 → 连线创建、状态清理
        editor.NodeClickCommand.Execute(station);
        Assert.False(device.IsLinkSource);

        var exported = editor.ExportSettings();
        Assert.Contains(exported.Links, l => l.FromDeviceSn == "PD-001" && l.FromChannelIndex == 0 && l.ToNodeId == "station-1");
    }

    [Fact]
    public async Task Save_WithValidationErrors_IsBlocked()
    {
        var source = MakeSource();
        source.Nodes.Add(new TopologyNodeSettings { Id = "dup", Kind = TopologyNodeKind.Device, X = 0, Y = 500, DeviceSn = "PD-001" });
        var editor = MakeEditor(out var config, source);

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Null(config.LastSavedTopology); // 重复占位 → 校验错误 → 未写盘
        Assert.True(editor.HasValidationErrors);
    }

    [Fact]
    public async Task Save_Valid_WritesConfigAndInvokesCallback()
    {
        var saved = (TopologySettings?)null;
        var config = new FakeRuntimeJsonConfigService();
        var editor = new ViewModels.TopologyEditorViewModel(
            MakeSource(),
            Options.Create(MakeDriver("PD-001")),
            new FakeChannelCatalog(
                new LaserChannel { Id = 11, DeviceSN = "PD-001", ChannelIndex = 0, ChannelName = "CH1", IsEnabled = true },
                new LaserChannel { Id = 12, DeviceSN = "PD-001", ChannelIndex = 1, ChannelName = "CH2", IsEnabled = true }),
            config,
            s => saved = s,
            () => { });

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(config.LastSavedTopology);
        Assert.NotNull(saved);
        Assert.Equal(3, saved!.Nodes.Count);
        Assert.Equal(2, saved.Links.Count);
    }

    [Fact]
    public void NodeDrag_SnapsToGrid()
    {
        var editor = MakeEditor(out _);
        var node = editor.Nodes.First(n => n.Id == "split-1");
        var startX = node.X;
        var startY = node.Y;

        editor.BeginDrag(node);
        editor.Drag(node, 13, 27); // 吸附到最近的 10px 网格

        Assert.Equal(startX + 10, node.X);
        Assert.Equal(startY + 30, node.Y);
    }
}
