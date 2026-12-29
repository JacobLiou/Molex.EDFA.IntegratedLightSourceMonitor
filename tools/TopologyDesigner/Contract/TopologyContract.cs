using System.Text.Json.Serialization;

namespace TopologyDesigner.Contract;

// ═══════════════════════════════════════════════════════════════════════════
// 拓扑契约（复制自主工程 src/LightSourceMonitor/Models/TopologySettings.cs）
//
// ⚠ 防漂移契约（本文件是刻意复制的第二份，用户决策：不抽共享库）：
//   1. 语义必须与主工程保持一致——改这里必须同步改主工程（反之亦然）；
//   2. 序列化口径必须一致：camelCase + 枚举 camelCase 字符串（见 TopologyJson）；
//   3. 加载时校验 Version（见 DesignerViewModel 的 schema 自检）；
//   4. 主工程侧的 TopologySettingsTests 是契约的行为基准（279 测试集内）。
// 唯一允许的差异：Validate 的设备清单来源从 DriverSettings 换成
// TopologyDeviceDirectory（离线快照），判定逻辑逐行同源。
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>
/// 机房拓扑配置 v2 —— 统一图模型（Node + Link）。
/// 物理布局与光路拓扑是同一份数据的两个投影：Rack 是容器节点（分组视觉），
/// Device/Splitter/Station 是画布图元（绝对坐标），Link 表达光路连接（通道→节点、节点→节点）。
/// v1（SiteName+Racks 树）读取后由 <see cref="NormalizeToV2"/> 自动迁移，无需手工改配置。
/// </summary>
public class TopologySettings
{
    /// <summary>v1 配置无此字段（0 → 触发迁移）；当前架构版本。</summary>
    public int Version { get; set; } = 2;

    public string SiteName { get; set; } = "";

    /// <summary>底图图片路径（机房照片描摹；相对布局文件目录或绝对路径）。v2 附加可选字段，主程序忽略。</summary>
    public string BackgroundImage { get; set; } = "";

    /// <summary>底图不透明度（0–1，默认 0.35）。v2 附加可选字段，主程序忽略。</summary>
    public double BackgroundOpacity { get; set; } = 0.35;

    public List<TopologyNodeSettings> Nodes { get; set; } = new();
    public List<TopologyLinkSettings> Links { get; set; } = new();

    /// <summary>v1 兼容字段：旧版层级树（Site→Rack→Slot）。仅在迁移时读取，迁移后清空。</summary>
    public List<TopologyRackSettings> Racks { get; set; } = new();

    /// <summary>
    /// v1 → v2 迁移（幂等）：Rack→容器节点（网格坐标×格尺寸），Slot→Device 节点（机柜内偏移，ContainerId 归属）。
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

    /// <summary>结构与跨域校验（语义与主工程 TopologySettings.Validate 逐行同源，设备清单来源换为离线快照）。</summary>
    public TopologyValidationResult Validate(TopologyDeviceDirectory directory)
    {
        var result = new TopologyValidationResult();

        if (Nodes.Count == 0)
            result.AddWarning("Topology: no nodes configured");

        var nodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownDeviceSns = new HashSet<string>(directory.PdSns.Concat(directory.WbaSns), StringComparer.OrdinalIgnoreCase);
        var occupiedSns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                result.AddError($"Topology: node with empty Id (label='{node.Label}')", node.Id);
                continue;
            }
            if (!nodeIds.Add(node.Id))
                result.AddError($"Topology: duplicate node Id '{node.Id}'", node.Id);

            if (node.Kind == TopologyNodeKind.Device)
            {
                if (string.IsNullOrWhiteSpace(node.DeviceSn))
                {
                    result.AddError($"Topology: device node '{node.Id}' has empty DeviceSn", node.Id);
                }
                else
                {
                    if (!occupiedSns.Add(node.DeviceSn))
                        result.AddError($"Topology: device '{node.DeviceSn}' placed in multiple nodes", node.Id, deviceSn: node.DeviceSn);
                    if (!knownDeviceSns.Contains(node.DeviceSn))
                        result.AddWarning($"Topology: node device '{node.DeviceSn}' not found in driver config (shown as uncollected)", node.Id, deviceSn: node.DeviceSn);
                }
            }
        }

        // 容器引用校验（独立于收集顺序：全部 Id 先行收集完毕）
        foreach (var node in Nodes.Where(n => !string.IsNullOrWhiteSpace(n.ContainerId)))
        {
            var container = Nodes.FirstOrDefault(n =>
                string.Equals(n.Id, node.ContainerId, StringComparison.OrdinalIgnoreCase));
            if (container is null)
                result.AddError($"Topology: node '{node.Id}' references unknown container '{node.ContainerId}'", node.Id);
            else if (container.Kind != TopologyNodeKind.Rack)
                result.AddError($"Topology: node '{node.Id}' container '{container.Id}' is not a rack", node.Id);
        }

        for (var linkIndex = 0; linkIndex < Links.Count; linkIndex++)
        {
            var link = Links[linkIndex];
            var hasChannelSource = !string.IsNullOrWhiteSpace(link.FromDeviceSn);
            if (!hasChannelSource && string.IsNullOrWhiteSpace(link.FromNodeId))
            {
                result.AddError("Topology: link without source (FromDeviceSn/FromChannelIndex or FromNodeId required)", linkIndex: linkIndex);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(link.FromNodeId) && !nodeIds.Contains(link.FromNodeId))
                result.AddError($"Topology: link from unknown node '{link.FromNodeId}'", linkIndex: linkIndex);

            if (string.IsNullOrWhiteSpace(link.ToNodeId))
            {
                result.AddError("Topology: link without target node", linkIndex: linkIndex);
                continue;
            }
            if (!nodeIds.Contains(link.ToNodeId))
                result.AddError($"Topology: link to unknown node '{link.ToNodeId}'", linkIndex: linkIndex);

            if (string.Equals(link.FromNodeId, link.ToNodeId, StringComparison.OrdinalIgnoreCase))
                result.AddError($"Topology: self loop on node '{link.ToNodeId}'", link.ToNodeId, linkIndex);
        }

        // 反向：采集域存在但拓扑未放置的设备（「未放置」收纳区，不算错误）
        foreach (var sn in knownDeviceSns)
        {
            if (!occupiedSns.Contains(sn))
                result.AddWarning($"Topology: device '{sn}' not placed on topology (shown in unplaced bin)", deviceSn: sn);
        }

        return result;
    }
}

public enum TopologyNodeKind
{
    Rack = 0,
    Device = 1,
    Splitter = 2,
    Station = 3
}

public class TopologyNodeSettings
{
    /// <summary>机房俯视画布格尺寸（v1 迁移用）。</summary>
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

    /// <summary>Device 节点：外键关联采集域（PD/WBA 的 DeviceSN）。</summary>
    public string DeviceSn { get; set; } = "";

    /// <summary>
    /// Device 节点：设备类型（Pd/Wm/Wba/自定义 Key；空 = 旧文件，加载时从 SN 推导）。
    /// v2 附加可选字段：主程序 System.Text.Json 反序列化默认跳过未知属性（前向兼容，不改主程序行为）；
    /// Key 约定与主程序 TopologyDeviceKind（Pd/Wba/…）对齐，Wm/自定义待主程序后续采用。
    /// </summary>
    public string DeviceType { get; set; } = "";

    /// <summary>Device 节点：所属机柜节点 Id（视觉分组；空 = 不归属任何机柜）。</summary>
    public string ContainerId { get; set; } = "";

    /// <summary>Splitter 端口数（纯显示用）。</summary>
    public int PortCount { get; set; }
}

/// <summary>光路边：源（设备通道或节点）→ 目标节点。通道级粒度支撑"影响面"语义。</summary>
public class TopologyLinkSettings
{
    public string FromDeviceSn { get; set; } = "";
    public int FromChannelIndex { get; set; }
    public string FromNodeId { get; set; } = "";
    public string ToNodeId { get; set; } = "";
}

/// <summary>v1 层级树遗留结构（读取迁移用）。</summary>
public class TopologyRackSettings
{
    public string RackId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Row { get; set; }
    public int Column { get; set; }
    public List<TopologySlotSettings> Slots { get; set; } = new();
}

public class TopologySlotSettings
{
    public int Position { get; set; }
    public string DeviceSn { get; set; } = "";
    public string Label { get; set; } = "";
}

public enum TopologyValidationSeverity
{
    Error,
    Warning
}

public sealed record TopologyValidationIssue(
    TopologyValidationSeverity Severity,
    string Message,
    string? NodeId = null,
    int? LinkIndex = null,
    string? DeviceSn = null);

public class TopologyValidationResult
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<TopologyValidationIssue> Issues { get; } = new();
    public bool IsValid => Errors.Count == 0;

    public void AddError(string message, string? nodeId = null, int? linkIndex = null, string? deviceSn = null)
    {
        Errors.Add(message);
        Issues.Add(new TopologyValidationIssue(TopologyValidationSeverity.Error, message, nodeId, linkIndex, deviceSn));
    }

    public void AddWarning(string message, string? nodeId = null, int? linkIndex = null, string? deviceSn = null)
    {
        Warnings.Add(message);
        Issues.Add(new TopologyValidationIssue(TopologyValidationSeverity.Warning, message, nodeId, linkIndex, deviceSn));
    }
}
