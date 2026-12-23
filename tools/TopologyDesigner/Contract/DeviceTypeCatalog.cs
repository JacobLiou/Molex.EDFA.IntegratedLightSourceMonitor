namespace TopologyDesigner.Contract;

/// <summary>设备类型描述：元件面板条目 + 节点卡徽章。</summary>
public sealed class DeviceTypeDescriptor
{
    /// <summary>类型 Key（持久化到节点 deviceType 字段；与主程序 TopologyDeviceKind 命名对齐）。</summary>
    public string Key { get; init; } = "";

    /// <summary>元件面板显示名。</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>节点卡头部徽章短名。</summary>
    public string Badge { get; init; } = "";

    /// <summary>元件面板按钮文本（含 + 前缀，与其他元件按钮一致）。</summary>
    public string PaletteText => $"+ {DisplayName}";
}

/// <summary>
/// 设备类型目录（可扩展）：内置 PD（光功率，多台，带通道）/ WM（波长计，系统级单台）/
/// WBA（环境监测，多台，温度角标），外加任意自定义类型 Key。
/// 新增内置类型 = BuiltIns 加一行；自定义类型由面板输入 Key，经节点 deviceType 字段持久化，
/// 重开文档后自动回到元件面板（RefreshDeviceTypePalette 合并文档中出现的自定义类型）。
/// 类型只影响设计器侧呈现与 SN 候选过滤，不改 v2 存储契约的其余语义。
/// </summary>
public static class DeviceTypeCatalog
{
    public static readonly IReadOnlyList<DeviceTypeDescriptor> BuiltIns = new[]
    {
        new DeviceTypeDescriptor { Key = "Pd", DisplayName = "PD 光功率", Badge = "PD" },
        new DeviceTypeDescriptor { Key = "Wm", DisplayName = "WM 波长计", Badge = "WM" },
        new DeviceTypeDescriptor { Key = "Wba", DisplayName = "WBA 环境监测", Badge = "WBA" }
    };

    public static bool IsBuiltIn(string key) =>
        BuiltIns.Any(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>取类型描述：内置精确匹配（忽略大小写）；空/未知 Key 按自定义或通用降级。</summary>
    public static DeviceTypeDescriptor ForKey(string? key)
    {
        var k = (key ?? "").Trim();
        var builtIn = BuiltIns.FirstOrDefault(d => string.Equals(d.Key, k, StringComparison.OrdinalIgnoreCase));
        if (builtIn is not null)
            return builtIn;

        return new DeviceTypeDescriptor
        {
            Key = k,
            DisplayName = k.Length == 0 ? "设备" : $"{k} 设备",
            Badge = k.Length == 0 ? "设备" : k
        };
    }
}
