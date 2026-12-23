using System.Globalization;
using System.Text;

namespace LightSourceDeviceTester;

/// <summary>响应类型：普通遥测帧 或 模块信息长报文（ASCII）。</summary>
public enum WbaResponseKind
{
    /// <summary>DD01 帧头 + 状态位[8:10] + 有符号 int16 数值[10:14] + DD02 帧尾。</summary>
    Telemetry,

    /// <summary>0x06 组模块信息：[10:-6] 为 ASCII 文本，分号分隔 vendor;PN;SN;固件版本;硬件版本。</summary>
    ModuleInfo
}

/// <summary>
/// WBA 串口 DD 帧协议纯解析逻辑（自包含实现，不依赖主工程）。
/// 行为对齐 src/LightSourceMonitor/Drivers/WbaFrame.cs 与 knowledge/domain/WBA指令.txt（Bridgewater 参考实现）：
/// 请求帧 dd 01 b2 b3 b4 b5 b6 b7 ck dd 02（11 字节，ck = XOR(b2..b7)）；
/// 响应帧 DD01 帧头 + DD02 帧尾，[8:10] 状态位（00 = 正常），[10:14] 有符号 int16。
/// </summary>
public static class WbaProtocol
{
    public const byte Sync = 0xDD;
    public const int RequestFrameLength = 11;

    /// <summary>hex 字符串转字节（兼容带空格/不带空格两种写法，如 "dd 01 01" 与 "dd0101"）。非法输入返回空数组。</summary>
    public static byte[] HexStringToBytes(string hex)
    {
        var cleaned = new string(hex.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
            return Array.Empty<byte>();

        var bytes = new byte[cleaned.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!byte.TryParse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, null, out bytes[i]))
                return Array.Empty<byte>();
        }
        return bytes;
    }

    /// <summary>字节转紧凑大写 hex 字符串（与主工程 WbaFrame.BytesToHexString 一致，用于解析）。</summary>
    public static string BytesToHexString(byte[] bytes)
        => string.Concat(bytes.Select(b => b.ToString("X2")));

    /// <summary>紧凑 hex 转带空格显示格式（如 "DD01FF" → "DD 01 FF"）。</summary>
    public static string ToSpacedHex(string compactHex)
    {
        if (compactHex.Length == 0)
            return string.Empty;

        var sb = new StringBuilder();
        for (var i = 0; i < compactHex.Length; i += 2)
        {
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(compactHex, i, 2);
        }
        return sb.ToString();
    }

    /// <summary>校验 11 字节请求帧结构（dd ... dd 02）与 XOR 校验和（帧[8] == XOR(帧[2..7])）。</summary>
    public static bool VerifyRequestChecksum(string hexCommand)
    {
        var bytes = HexStringToBytes(hexCommand);
        if (bytes.Length != RequestFrameLength)
            return false;

        if (bytes[0] != Sync || bytes[9] != Sync || bytes[10] != 0x02)
            return false;

        var xor = 0;
        for (var i = 2; i <= 7; i++)
            xor ^= bytes[i];

        return bytes[8] == (byte)xor;
    }

    /// <summary>响应帧结构校验：DD01 帧头 + DD02 帧尾，且至少能承载状态位与数值（≥14 个 hex 字符）。</summary>
    public static bool IsFrameStructureOk(string hexResponse)
        => hexResponse.Length >= 14
           && hexResponse.StartsWith("DD01", StringComparison.OrdinalIgnoreCase)
           && hexResponse.EndsWith("DD02", StringComparison.OrdinalIgnoreCase);

    /// <summary>读取响应状态位 [8:10]；00 = 正常。</summary>
    public static bool TryGetStatusOk(string hexResponse, out bool isOk)
    {
        isOk = false;
        if (hexResponse.Length < 10)
            return false;

        isOk = hexResponse.Substring(8, 2) == "00";
        return true;
    }

    /// <summary>提取 [10:14] 的 4 位十六进制有符号整数（原始值，不含 ×0.1 / ×0.01 换算）。</summary>
    public static bool TryParseValue(string hexResponse, out double value)
    {
        value = 0;
        if (hexResponse.Length < 14)
            return false;

        if (!int.TryParse(hexResponse.Substring(10, 4), NumberStyles.HexNumber, null, out var rawValue))
            return false;

        value = ToSignedInt16(rawValue);
        return true;
    }

    /// <summary>无符号 16 位值转有符号（如 0xFF9C → -100）。</summary>
    public static short ToSignedInt16(int value)
        => value > 0x7FFF ? (short)(value - 0x10000) : (short)value;

    /// <summary>
    /// 模块信息响应负载：[10:-6]（跳过 5 字节帧头，去掉尾部 3 字节 ck DD 02）转 ASCII 文本。
    /// \r 替换为 \t（对齐知识文档 to_ascii 行为），其余非可打印字符替换为 '.'。
    /// </summary>
    public static string DecodeAsciiPayload(string hexResponse)
    {
        var payloadLength = hexResponse.Length - 10 - 6;
        if (payloadLength <= 0)
            return string.Empty;

        var sb = new StringBuilder();
        for (var i = 10; i + 1 < hexResponse.Length - 6; i += 2)
        {
            var b = Convert.ToByte(hexResponse.Substring(i, 2), 16);
            if (b == '\r') sb.Append('\t');
            else if (b is >= 0x20 and <= 0x7E) sb.Append((char)b);
            else sb.Append('.');
        }
        return sb.ToString();
    }

    /// <summary>解析模块信息字段（分号分隔：vendor;PN;SN;固件版本;硬件版本）。</summary>
    public static string[] ParseModuleInfoFields(string hexResponse)
        => DecodeAsciiPayload(hexResponse).Split(';');
}
