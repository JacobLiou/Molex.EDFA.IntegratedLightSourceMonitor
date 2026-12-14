using System.Text.RegularExpressions;

namespace LightSourceMonitor.Drivers;

/// <summary>PD 阵列数值换算的纯逻辑（与 USB IO 解耦，供单元测试使用）。</summary>
internal static class PdConversions
{
    public const int MaxPdChannel = 33;

    /// <summary>固件返回的 raw 有符号整数 → dBm（÷100）。</summary>
    public static double RawToDbm(short raw) => raw / 100.0;

    /// <summary>从 MFG 文本（0xFF01）解析 PD 通道数，如 "PD Count: 32"；缺失/非法返回 false，上限 33。</summary>
    public static bool TryParsePdCountFromMfgText(string text, out int pdCount)
    {
        pdCount = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var m = Regex.Match(text, @"PD\s*Count\s*:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success)
            return false;

        if (!int.TryParse(m.Groups[1].Value, out var n) || n < 1)
            return false;

        pdCount = Math.Min(n, MaxPdChannel);
        return true;
    }
}
