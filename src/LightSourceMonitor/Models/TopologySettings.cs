namespace LightSourceMonitor.Models;

/// <summary>
/// 机房拓扑配置 v2 —— 统一图模型（Node + Link）。
/// 物理布局与光路拓扑是同一份数据的两个投影：Rack 是容器节点（分组视觉），
/// Device/Splitter/Station 是画布图元（绝对坐标），Link 表达光路连接（通道→节点、节点→节点）。
/// v1（SiteName+Racks 树）读取后由 <see cref="NormalizeToV2"/> 自动迁移，无需手工改配置。
/// 配置文件：config/TopologyConfig.json；加载失败/缺失 → 空配置（拓扑页引导文案，不阻断启动）。
/// </summary>
public class TopologySettings
{
    /// <summary>v1 配置无此字段（0 → 触发迁移）；当前架构版本。</summary>
    public int Version { get; set; } = 2;

    public string SiteName { get; set; } = "";
    public List<TopologyNodeSettings> Nodes { get; set; } = new();
    public List<TopologyLinkSettings> Links { get; set; } = new();

    /// <summary>v1 兼容字段：旧版层级树（Site→Rack→Slot）。仅在 <see cref="NormalizeToV2"/> 迁移时读取，迁移后清空。</summary>
    public List<TopologyRackSettings> Racks { get; set; } = new();

    /// <summary>
    /// v1 → v2 迁移（幂等）：Rack→容器节点（网格坐标×格尺寸），Slot→Device 节点（机柜内偏移，ContainerId 归属）。
    /// 已是 v2（Nodes 非空且无 v1 Racks）时原样返回。
    /// </summary>
    public void NormalizeToV2()
    {
        var isV1 = Nodes.Count == 0 && Racks.Count > 0;
        if (!isV1)
        {
            Version = 2;
            return;
        }

        Nodes = new List<TopologyNodeSettings>();
        foreach (var rack in Racks)
        {
            var rackId = string.IsNullOrWhiteSpace(rack.RackId) ? $"rack-{Nodes.Count}" : rack.RackId;
            var rackNode = new TopologyNodeSettings
            {
                Id = rackId,
                Kind = TopologyNodeKind.Rack,
                X = rack.Column * TopologyNodeSettings.RackCellWidth,
                Y = rack.Row * TopologyNodeSettings.RackCellHeight,
                Label = string.IsNullOrWhiteSpace(rack.Name) ? rackId : rack.Name
            };
            Nodes.Add(rackNode);

            foreach (var slot in rack.Slots.OrderBy(s => s.Position))
            {
                var deviceId = $"dev-{slot.DeviceSn}";
                Nodes.Add(new TopologyNodeSettings
                {
                    Id = deviceId,
                    Kind = TopologyNodeKind.Device,
                    X = rackNode.X + TopologyNodeSettings.DeviceInsetX,
                    Y = rackNode.Y + TopologyNodeSettings.DeviceInsetY
                        + (slot.Position > 0 ? slot.Position - 1 : 0) * TopologyNodeSettings.DevicePitchY,
                    Label = slot.Label,
                    DeviceSn = slot.DeviceSn,
                    ContainerId = rackId
                });
            }
        }

        Racks = new List<TopologyRackSettings>();
        Links ??= new List<TopologyLinkSettings>();
        Version = 2;
    }

    /// <summary>
    /// 结构与跨域校验。拓扑是展示增强层：失败只记日志不阻断启动。
    /// 通道级 Link 引用（FromChannelId 是否真实存在）由 VM 层结合 ChannelCatalog 判定，此处只做图结构校验。
    /// </summary>
    public TopologyValidationResult Validate(DriverSettings driverSettings)
    {
        var result = new TopologyValidationResult();

        if (Nodes.Count == 0)
            result.Warnings.Add("Topology: no nodes configured");

        var nodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownDeviceSns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        knownDeviceSns.UnionWith(driverSettings.GetEffectiveDevices().Select(d => d.DeviceSN));
        knownDeviceSns.UnionWith(driverSettings.GetEffectiveWbaDevices().Select(d => d.DeviceSN));

        var occupiedSns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                result.Errors.Add($"Topology: node with empty Id (label='{node.Label}')");
                continue;
            }
            if (!nodeIds.Add(node.Id))
                result.Errors.Add($"Topology: duplicate node Id '{node.Id}'");

            if (node.Kind == TopologyNodeKind.Device)
            {
                if (string.IsNullOrWhiteSpace(node.DeviceSn))
                {
                    result.Errors.Add($"Topology: device node '{node.Id}' has empty DeviceSn");
                }
                else
                {
                    if (!occupiedSns.Add(node.DeviceSn))
                        result.Errors.Add($"Topology: device '{node.DeviceSn}' placed in multiple nodes");
                    if (!knownDeviceSns.Contains(node.DeviceSn))
                        result.Warnings.Add($"Topology: node device '{node.DeviceSn}' not found in Driver settings (shown as uncollected)");
                }
            }
        }

        // 容器引用校验（独立于收集顺序：全部 Id 先行收集完毕）
        foreach (var node in Nodes.Where(n => !string.IsNullOrWhiteSpace(n.ContainerId)))
        {
            var container = Nodes.FirstOrDefault(n =>
                string.Equals(n.Id, node.ContainerId, StringComparison.OrdinalIgnoreCase));
            if (container is null)
                result.Errors.Add($"Topology: node '{node.Id}' references unknown container '{node.ContainerId}'");
            else if (container.Kind != TopologyNodeKind.Rack)
                result.Errors.Add($"Topology: node '{node.Id}' container '{container.Id}' is not a rack");
        }

        foreach (var link in Links)
        {
            var hasChannelSource = !string.IsNullOrWhiteSpace(link.FromDeviceSn);
            if (!hasChannelSource && string.IsNullOrWhiteSpace(link.FromNodeId))
            {
                result.Errors.Add("Topology: link without source (FromDeviceSn/FromChannelIndex or FromNodeId required)");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(link.FromNodeId) && !nodeIds.Contains(link.FromNodeId))
                result.Errors.Add($"Topology: link from unknown node '{link.FromNodeId}'");

            if (string.IsNullOrWhiteSpace(link.ToNodeId))
            {
                result.Errors.Add("Topology: link without target node");
                continue;
            }
            if (!nodeIds.Contains(link.ToNodeId))
                result.Errors.Add($"Topology: link to unknown node '{link.ToNodeId}'");

            if (string.Equals(link.FromNodeId, link.ToNodeId, StringComparison.OrdinalIgnoreCase))
                result.Errors.Add($"Topology: self loop on node '{link.ToNodeId}'");
        }

        // 反向：采集域存在但拓扑未放置的设备（「未放置」收纳区，不算错误）
        foreach (var sn in knownDeviceSns)
        {
            if (!occupiedSns.Contains(sn))
                result.Warnings.Add($"Topology: device '{sn}' not placed on topology (shown in unplaced bin)");
        }

        return result;
    }
}

public enum TopologyNodeKind
{
    /// <summary>机柜（容器节点，仅分组视觉，不承载遥测）。</summary>
    Rack = 0,

    /// <summary>采集设备（PD/WBA，外键 DeviceSN，通道 chips 挂载其上）。</summary>
    Device = 1,

    /// <summary>分光器/耦合器（纯拓扑实体，无遥测；状态由下游通道推断）。</summary>
    Splitter = 2,

    /// <summary>工位（光的消费端，一等节点；状态由上游通道推断）。</summary>
    Station = 3
}

public class TopologyNodeSettings
{
    /// <summary>机房俯视画布格尺寸（v1 迁移用，与 Phase A 渲染一致）。</summary>
    public const double RackCellWidth = 176;
    public const double RackCellHeight = 196;

    /// <summary>v1 迁移：设备节点在机柜内的偏移与纵向间距。</summary>
    public const double DeviceInsetX = 16;
    public const double DeviceInsetY = 36;
    public const double DevicePitchY = 96;

    public string Id { get; set; } = "";
    public TopologyNodeKind Kind { get; set; }

    /// <summary>画布绝对坐标（Rack 容器视觉在底层，Device 坐标落在其区域内）。</summary>
    public double X { get; set; }
    public double Y { get; set; }

    public string Label { get; set; } = "";

    /// <summary>Device 节点：外键关联 DriverSettings（PD/WBA 的 DeviceSN）。</summary>
    public string DeviceSn { get; set; } = "";

    /// <summary>Device 节点：所属机柜节点 Id（视觉分组；空 = 不归属任何机柜）。</summary>
    public string ContainerId { get; set; } = "";

    /// <summary>Splitter 端口数（纯显示用）。</summary>
    public int PortCount { get; set; }
}

/// <summary>光路边：源（设备通道或节点）→ 目标节点。通道级粒度支撑"影响面"语义。</summary>
public class TopologyLinkSettings
{
    /// <summary>源：设备 SN（人类可写、稳定——比 FNV 哈希通道 Id 更适合手写配置）。</summary>
    public string FromDeviceSn { get; set; } = "";

    /// <summary>源：设备通道下标（与 <see cref="FromDeviceSn"/> 配合，从 0 起）。</summary>
    public int FromChannelIndex { get; set; }

    /// <summary>源：节点 Id（如 分光器→工位）。与 <see cref="FromDeviceSn"/> 二选一。</summary>
    public string FromNodeId { get; set; } = "";

    public string ToNodeId { get; set; } = "";
}

/// <summary>v1 层级树遗留结构（读取迁移用，见 <see cref="TopologySettings.NormalizeToV2"/>）。</summary>
public class TopologyRackSettings
{
    public string RackId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Row { get; set; }
    public int Column { get; set; }
    public List<TopologySlotSettings> Slots { get; set; } = new();
}

/// <summary>v1 层级树遗留结构（读取迁移用）。</summary>
public class TopologySlotSettings
{
    public int Position { get; set; }
    public string DeviceSn { get; set; } = "";
    public string Label { get; set; } = "";
}

public class TopologyValidationResult
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool IsValid => Errors.Count == 0;
}
