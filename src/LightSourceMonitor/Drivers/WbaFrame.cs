namespace LightSourceMonitor.Drivers;

/// <summary>
/// WBA 串口 `DD` 帧协议的纯解析逻辑（与 <see cref="WbaDriver"/> 的 IO 解耦，供单元测试使用）。
/// 协议依据：knowledge/domain/WBA指令.txt（Bridgewater WBA 参考实现）。
/// 请求帧：dd 01 b2 b3 b4 b5 b6 b7 ck dd 02，ck = XOR(b2..b7)。
/// 响应值：十六进制字符串 [10:14] 为有符号 int16（温度 ×0.1，电压/气压 ×0.01）；状态位 [8:10]。
/// </summary>
internal static class WbaFrame
{
    public const byte Sync = 0xDD;

    /// <summary>校验 11 字节请求帧结构（dd ... dd 02）与 XOR 校验和（帧[8] == XOR(帧[2..7])）。</summary>
    public static bool VerifyRequestChecksum(string hexCommand)
    {
        var bytes = HexStringToBytes(hexCommand);
        if (bytes.Length != 11)
            return false;

        if (bytes[0] != Sync || bytes[9] != Sync || bytes[10] != 0x02)
            return false;

        var xor = 0;
        for (var i = 2; i <= 7; i++)
            xor ^= bytes[i];

        return bytes[8] == (byte)xor;
    }

    /// <summary>从响应中提取 [10:14] 位置的 4 位十六进制有符号整数（原始值，不含 ×0.1 / ×0.01 换算）。</summary>
    public static bool TryParseValue(string hexResponse, out double value)
    {
        value = 0;

        if (hexResponse.Length < 14)
            return false;

        var hexStr = hexResponse.Substring(10, 4);
        if (!int.TryParse(hexStr, System.Globalization.NumberStyles.HexNumber, null, out var rawValue))
            return false;

        value = ToSignedInt16(rawValue);
        return true;
    }

    /// <summary>读取响应状态位 [8:10]；00 = 正常。</summary>
    public static bool TryGetStatusOk(string hexResponse, out bool isOk)
    {
        isOk = false;

        if (hexResponse.Length < 10)
            return false;

        isOk = hexResponse.Substring(8, 2) == "00";
        return true;
    }

    /// <summary>
    /// 解析模块信息响应（组码 0x06 read_ModuleInfo）：[10:-6] 为 ASCII 文本，
    /// 分号分隔 vendor;PN;SN;FW;HW（厂商 Python 原型 to_ascii + split(";") 语义）。
    /// 尾部 3 字节（6 个 hex 字符）为校验 + DD 02 帧尾，不在负载内。
    /// </summary>
    public static bool TryParseModuleInfo(string hexResponse, out Models.WbaModuleInfo? info)
    {
        info = null;

        // 最小合法长度：DD01 + 3 字节头 + 状态（[8:10]）+ 至少 5 字节 ASCII（"a;b;c;d;e" 需 9）+ 3 字节尾
        if (hexResponse.Length < 10 + 9 + 6)
            return false;

        if (!hexResponse.StartsWith("DD01", StringComparison.OrdinalIgnoreCase)
            || !hexResponse.EndsWith("DD02", StringComparison.OrdinalIgnoreCase))
            return false;

        if (hexResponse.Substring(8, 2) != "00")
            return false;

        var bytes = new byte[(hexResponse.Length - 6 - 10) / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!byte.TryParse(hexResponse.Substring(10 + i * 2, 2),
                    System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                return false;
        }

        var text = System.Text.Encoding.ASCII.GetString(bytes);
        var fields = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 5)
            return false;

        info = new Models.WbaModuleInfo(
            Vendor: fields[0],
            PartNumber: fields[1],
            SerialNumber: fields[2],
            FirmwareVersion: fields[3],
            HardwareVersion: fields[4]);
        return true;
    }

    public static byte[] HexStringToBytes(string hexString)
    {
        var parts = hexString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                return new byte[0];
        }
        return bytes;
    }

    public static string BytesToHexString(byte[] bytes)
    {
        return string.Concat(bytes.Select(b => b.ToString("X2")));
    }

    /// <summary>无符号 16 位值转有符号（如 0xFF9C → -100）。</summary>
    public static short ToSignedInt16(int value)
    {
        if (value > 0x7FFF)
            return (short)(value - 0x10000);
        return (short)value;
    }
}
