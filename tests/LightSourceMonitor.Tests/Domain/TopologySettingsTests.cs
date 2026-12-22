using LightSourceMonitor.Models;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

/// <summary>
/// 拓扑配置 v2（统一图模型）校验与 v1 → v2 迁移。
/// 拓扑是展示增强层——校验失败只产生 Error 记录（供日志），不抛异常；未知/未放置设备走 Warning 软着陆。
/// </summary>
public class TopologySettingsTests
{
    private static DriverSettings MakeDriver(params string[] pdSns)
    {
        var driver = new DriverSettings();
        foreach (var sn in pdSns)
        {
            driver.Devices.Add(new PdDeviceSettings
            {
                DeviceSN = sn,
                UsbAddress = "SIM",
                Enabled = true,
                Channels = [new PdChannelSettings { ChannelIndex = 0, ChannelName = "CH1", IsEnabled = true }]
            });
        }
        return driver;
    }

    private static TopologySettings MakeV2Topology() => new()
    {
        SiteName = "S",
        Nodes =
        [
            new TopologyNodeSettings { Id = "rack-1", Kind = TopologyNodeKind.Rack, X = 0, Y = 0, Label = "R1" },
            new TopologyNodeSettings { Id = "dev-1", Kind = TopologyNodeKind.Device, X = 16, Y = 36, DeviceSn = "PD-001", ContainerId = "rack-1" },
            new TopologyNodeSettings { Id = "station-1", Kind = TopologyNodeKind.Station, X = 800, Y = 60, Label = "工位 A12" },
            new TopologyNodeSettings { Id = "split-1", Kind = TopologyNodeKind.Splitter, X = 500, Y = 100, PortCount = 8 }
        ],
        Links =
        [
            new TopologyLinkSettings { FromDeviceSn = "PD-001", FromChannelIndex = 0, ToNodeId = "split-1" },
            new TopologyLinkSettings { FromNodeId = "split-1", ToNodeId = "station-1" }
        ]
    };

    // ── v1 → v2 迁移 ────────────────────────────────────────────

    [Fact]
    public void Normalize_V1Racks_ConvertsToNodes()
    {
        var v1 = new TopologySettings
        {
            Racks =
            [
                new TopologyRackSettings
                {
                    RackId = "R1", Name = "机柜 1", Row = 1, Column = 2,
                    Slots = [new TopologySlotSettings { Position = 2, DeviceSn = "PD-001", Label = "PD" }]
                }
            ]
        };

        v1.NormalizeToV2();

        Assert.Equal(2, v1.Nodes.Count);
        Assert.Empty(v1.Racks);

        var rack = v1.Nodes.Single(n => n.Kind == TopologyNodeKind.Rack);
        Assert.Equal("R1", rack.Id);
        Assert.Equal(2 * TopologyNodeSettings.RackCellWidth, rack.X);
        Assert.Equal(1 * TopologyNodeSettings.RackCellHeight, rack.Y);

        var device = v1.Nodes.Single(n => n.Kind == TopologyNodeKind.Device);
        Assert.Equal("PD-001", device.DeviceSn);
        Assert.Equal(rack.Id, device.ContainerId, ignoreCase: true);
        // 槽位 Position=2 → 纵向第二档
        Assert.Equal(rack.Y + TopologyNodeSettings.DeviceInsetY + TopologyNodeSettings.DevicePitchY, device.Y);
    }

    [Fact]
    public void Normalize_AlreadyV2_Idempotent()
    {
        var v2 = MakeV2Topology();
        v2.NormalizeToV2();

        Assert.Equal(2, v2.Version);
        Assert.Equal(4, v2.Nodes.Count);
        Assert.Equal(2, v2.Links.Count);
    }

    [Fact]
    public void Normalize_EmptyConfig_NoOp()
    {
        var empty = new TopologySettings();
        empty.NormalizeToV2();

        Assert.Empty(empty.Nodes);
        Assert.Equal(2, empty.Version);
    }

    // ── v2 结构校验 ────────────────────────────────────────────

    [Fact]
    public void EmptyTopology_IsValidButWarns()
    {
        var result = new TopologySettings().Validate(MakeDriver("PD-001"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("no nodes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnknownDeviceSn_WarnsNotErrors()
    {
        var topology = MakeV2Topology();
        topology.Nodes.First(n => n.Kind == TopologyNodeKind.Device).DeviceSn = "GHOST-SN";

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("GHOST-SN") && w.Contains("not found", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnplacedDevice_Warns()
    {
        var result = MakeV2Topology().Validate(MakeDriver("PD-001", "PD-002"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("PD-002") && w.Contains("not placed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SameDeviceInTwoNodes_Errors()
    {
        var topology = MakeV2Topology();
        topology.Nodes.Add(new TopologyNodeSettings
            { Id = "dev-2", Kind = TopologyNodeKind.Device, X = 20, Y = 500, DeviceSn = "PD-001" });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("multiple nodes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DuplicateNodeId_Errors()
    {
        var topology = MakeV2Topology();
        topology.Nodes.Add(new TopologyNodeSettings
            { Id = "station-1", Kind = TopologyNodeKind.Station, X = 0, Y = 900, Label = "重复" });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("duplicate node Id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnknownContainer_Errors()
    {
        var topology = MakeV2Topology();
        topology.Nodes.First(n => n.Kind == TopologyNodeKind.Device).ContainerId = "ghost-rack";

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("unknown container", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ContainerMustBeRack_ErrorsWhenStation()
    {
        var topology = MakeV2Topology();
        topology.Nodes.First(n => n.Kind == TopologyNodeKind.Device).ContainerId = "station-1";

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("is not a rack", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DeviceNodeWithoutSn_Errors()
    {
        var topology = MakeV2Topology();
        topology.Nodes.First(n => n.Kind == TopologyNodeKind.Device).DeviceSn = "";

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("empty DeviceSn", StringComparison.OrdinalIgnoreCase));
    }

    // ── v2 链路校验 ────────────────────────────────────────────

    [Fact]
    public void LinkWithoutSource_Errors()
    {
        var topology = MakeV2Topology();
        topology.Links.Add(new TopologyLinkSettings { ToNodeId = "station-1" });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("without source", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LinkToUnknownNode_Errors()
    {
        var topology = MakeV2Topology();
        topology.Links.Add(new TopologyLinkSettings { FromDeviceSn = "PD-001", FromChannelIndex = 1, ToNodeId = "ghost" });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("link to unknown node", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LinkSelfLoop_Errors()
    {
        var topology = MakeV2Topology();
        topology.Links.Add(new TopologyLinkSettings { FromNodeId = "station-1", ToNodeId = "station-1" });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("self loop", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidChain_NoErrors()
    {
        var result = MakeV2Topology().Validate(MakeDriver("PD-001"));

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }
}
