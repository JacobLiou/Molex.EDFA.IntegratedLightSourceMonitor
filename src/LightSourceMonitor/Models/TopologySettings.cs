namespace LightSourceMonitor.Models;

/// <summary>
/// 机房物理拓扑配置（Phase A：JSON 手写，运行时只读渲染）。
/// 位置域与采集域（<see cref="DriverSettings"/>）通过 DeviceSN 弱关联：
/// 拓扑引用了不存在的设备、或设备未上拓扑，只产生提示（黄/灰显示），不阻断监控主功能。
/// 配置文件：config/TopologyConfig.json（缺失时拓扑页显示引导文案）。
/// </summary>
public class TopologySettings
{
    public string SiteName { get; set; } = "";
    public List<TopologyRackSettings> Racks { get; set; } = new();

    /// <summary>
    /// 校验拓扑配置与采集配置的一致性。
    /// 拓扑是展示增强层：校验失败只记日志，不阻断启动（与 Driver 校验的阻断行为刻意不同）。
    /// </summary>
    public TopologyValidationResult Validate(DriverSettings driverSettings)
    {
        var result = new TopologyValidationResult();

        if (Racks.Count == 0)
            result.Warnings.Add("Topology: no racks configured");

        var knownDeviceSns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        knownDeviceSns.UnionWith(driverSettings.GetEffectiveDevices().Select(d => d.DeviceSN));
        knownDeviceSns.UnionWith(driverSettings.GetEffectiveWbaDevices().Select(d => d.DeviceSN));

        var rackIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rackPositions = new HashSet<(int Row, int Column)>();
        var occupiedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rack in Racks)
        {
            if (string.IsNullOrWhiteSpace(rack.RackId))
            {
                result.Errors.Add($"Topology: rack with empty RackId (name='{rack.Name}')");
            }
            else if (!rackIds.Add(rack.RackId))
            {
                result.Errors.Add($"Topology: duplicate RackId '{rack.RackId}'");
            }

            if (!rackPositions.Add((rack.Row, rack.Column)))
                result.Errors.Add($"Topology: racks overlap at grid ({rack.Row},{rack.Column})");

            var slotPositions = new HashSet<int>();
            foreach (var slot in rack.Slots)
            {
                if (string.IsNullOrWhiteSpace(slot.DeviceSn))
                {
                    result.Errors.Add($"Topology: rack '{rack.RackId}' slot {slot.Position} has empty DeviceSn");
                    continue;
                }

                if (!slotPositions.Add(slot.Position))
                    result.Warnings.Add($"Topology: rack '{rack.RackId}' duplicate slot position {slot.Position}");

                if (!occupiedSlots.Add(slot.DeviceSn))
                    result.Errors.Add($"Topology: device '{slot.DeviceSn}' placed in multiple slots");

                if (!knownDeviceSns.Contains(slot.DeviceSn))
                    result.Warnings.Add($"Topology: slot device '{slot.DeviceSn}' not found in Driver settings (shown as uncollected)");
            }
        }

        // 反向：采集配置中存在、但拓扑未放置的设备（页内「未放置」收纳区，不算错误）
        foreach (var sn in knownDeviceSns)
        {
            if (!occupiedSlots.Contains(sn))
                result.Warnings.Add($"Topology: device '{sn}' not placed on any rack (shown in unplaced bin)");
        }

        return result;
    }
}

public class TopologyRackSettings
{
    public string RackId { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>机房网格行（0 起，自上而下）。</summary>
    public int Row { get; set; }

    /// <summary>机房网格列（0 起，自左向右）。</summary>
    public int Column { get; set; }

    public List<TopologySlotSettings> Slots { get; set; } = new();
}

public class TopologySlotSettings
{
    /// <summary>槽位序号（机柜正视自上而下，纯显示用）。</summary>
    public int Position { get; set; }

    /// <summary>外键：关联 DriverSettings 的 PD 设备 DeviceSN 或 WBA 设备 DeviceSN。</summary>
    public string DeviceSn { get; set; } = "";

    /// <summary>槽位标签（如 "1U"、"功率监测"，纯显示用，可空）。</summary>
    public string Label { get; set; } = "";
}

public class TopologyValidationResult
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool IsValid => Errors.Count == 0;
}
