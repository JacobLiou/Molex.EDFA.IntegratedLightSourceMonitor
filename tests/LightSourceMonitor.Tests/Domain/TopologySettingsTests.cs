using LightSourceMonitor.Models;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

/// <summary>
/// 拓扑配置校验（位置域与采集域的弱关联契约）：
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

    private static TopologySettings MakeTopology() => new()
    {
        SiteName = "S",
        Racks =
        [
            new TopologyRackSettings
            {
                RackId = "R1",
                Name = "Rack 1",
                Row = 0,
                Column = 0,
                Slots = [new TopologySlotSettings { Position = 1, DeviceSn = "PD-001" }]
            }
        ]
    };

    [Fact]
    public void EmptyTopology_IsValidButWarns()
    {
        var result = new TopologySettings().Validate(MakeDriver("PD-001"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("no racks", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnknownDeviceSn_WarnsNotErrors()
    {
        var topology = MakeTopology();
        topology.Racks[0].Slots[0].DeviceSn = "GHOST-SN";

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("GHOST-SN") && w.Contains("not found", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnplacedDevice_Warns()
    {
        var result = MakeTopology().Validate(MakeDriver("PD-001", "PD-002"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("PD-002") && w.Contains("not placed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SameDeviceInTwoSlots_Errors()
    {
        var topology = MakeTopology();
        topology.Racks.Add(new TopologyRackSettings
        {
            RackId = "R2",
            Row = 0,
            Column = 1,
            Slots = [new TopologySlotSettings { Position = 1, DeviceSn = "PD-001" }]
        });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("multiple slots", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void OverlappingRackGrid_Errors()
    {
        var topology = MakeTopology();
        topology.Racks.Add(new TopologyRackSettings
        {
            RackId = "R2",
            Row = 0,
            Column = 0,
            Slots = [new TopologySlotSettings { Position = 1, DeviceSn = "PD-001" }]
        });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("overlap", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EmptySlotDeviceSn_Errors()
    {
        var topology = MakeTopology();
        topology.Racks[0].Slots[0].DeviceSn = "";

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("empty DeviceSn", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DuplicateRackId_Errors()
    {
        var topology = MakeTopology();
        topology.Racks.Add(new TopologyRackSettings
        {
            RackId = "R1",
            Row = 1,
            Column = 0,
            Slots = [new TopologySlotSettings { Position = 1, DeviceSn = "PD-001" }]
        });

        var result = topology.Validate(MakeDriver("PD-001"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("duplicate RackId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DuplicateSlotPositionInSameRack_Warns()
    {
        var topology = MakeTopology();
        topology.Racks[0].Slots.Add(new TopologySlotSettings { Position = 1, DeviceSn = "PD-002" });

        var result = topology.Validate(MakeDriver("PD-001", "PD-002"));

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("duplicate slot position", StringComparison.OrdinalIgnoreCase));
    }
}
