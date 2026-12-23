namespace LightSourceDeviceTester;

/// <summary>一条可下发的 WBA 只读指令（DD 帧）。</summary>
public sealed class WbaCommandDefinition
{
    public required string Name { get; init; }

    /// <summary>指令分组（如 温度 0x96 / 电压 0x97 / 气压 0x98 / 信息 0x06）。</summary>
    public required string Group { get; init; }

    /// <summary>请求帧 hex（11 字节）。</summary>
    public required string RequestHex { get; init; }

    /// <summary>数值换算系数（温度 ×0.1，电压/气压 ×0.01）。</summary>
    public double Scale { get; init; } = 1.0;

    public string Unit { get; init; } = string.Empty;

    /// <summary>发送后等待响应的时间（模块信息为 ASCII 长报文，需 1000ms）。</summary>
    public int ResponseDelayMs { get; init; } = 200;

    public WbaResponseKind ResponseKind { get; init; } = WbaResponseKind.Telemetry;

    public string Note { get; init; } = string.Empty;
}

/// <summary>
/// WBA 全量只读指令表。来源：knowledge/domain/WBA指令.txt（Bridgewater 参考实现）。
/// 温度 0x96 组（×0.1 °C）、电压 0x97 组（×0.01 V）、气压 0x98 组（×0.01）、模块信息 0x06 组（2026-12-22 厂商最新给定，主驱动尚未集成）。
/// </summary>
public static class WbaCommands
{
    public static readonly IReadOnlyList<WbaCommandDefinition> All = new WbaCommandDefinition[]
    {
        // 温度 0x96 组（读取顺序与主工程 WbaDriver.ReadTemperatures 一致：Case/Switch/Board/Lid）
        new() { Name = "温度 Case",   Group = "温度 0x96", RequestHex = "DD 01 01 05 02 96 03 00 93 DD 02", Scale = 0.1, Unit = "°C" },
        new() { Name = "温度 Switch", Group = "温度 0x96", RequestHex = "DD 01 01 05 02 96 01 00 91 DD 02", Scale = 0.1, Unit = "°C" },
        new() { Name = "温度 Board",  Group = "温度 0x96", RequestHex = "DD 01 01 05 02 96 02 00 92 DD 02", Scale = 0.1, Unit = "°C" },
        new() { Name = "温度 Lid",    Group = "温度 0x96", RequestHex = "DD 01 01 05 02 96 04 00 94 DD 02", Scale = 0.1, Unit = "°C" },

        // 电压 0x97 组
        new() { Name = "电压 1", Group = "电压 0x97", RequestHex = "DD 01 01 05 02 97 01 00 90 DD 02", Scale = 0.01, Unit = "V" },
        new() { Name = "电压 2", Group = "电压 0x97", RequestHex = "DD 01 01 05 02 97 02 00 93 DD 02", Scale = 0.01, Unit = "V" },
        new() { Name = "电压 3", Group = "电压 0x97", RequestHex = "DD 01 01 05 02 97 03 00 92 DD 02", Scale = 0.01, Unit = "V" },
        new() { Name = "电压 4", Group = "电压 0x97", RequestHex = "DD 01 01 05 02 97 04 00 95 DD 02", Scale = 0.01, Unit = "V" },

        // 气压 0x98 组（状态位非 00 时设备报错，需按帧检查）
        new() { Name = "大气压", Group = "气压 0x98", RequestHex = "DD 01 01 05 02 98 01 00 9F DD 02", Scale = 0.01, Note = "状态位非 00 时设备报错" },

        // 模块信息 0x06 组（区别于遥测组 96/97/98；响应为 ASCII 长报文，等待 1s）
        new()
        {
            Name = "模块信息", Group = "信息 0x06",
            RequestHex = "DD 01 01 05 02 06 01 00 01 DD 02",
            ResponseKind = WbaResponseKind.ModuleInfo,
            ResponseDelayMs = 1000,
            Note = "vendor;PN;SN;固件版本;硬件版本（2026-12-22 厂商给定，主驱动尚未集成）"
        },
    };
}
