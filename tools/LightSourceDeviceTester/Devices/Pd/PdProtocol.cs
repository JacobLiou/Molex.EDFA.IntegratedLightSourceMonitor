using System.IO;
using System.Text.RegularExpressions;

namespace LightSourceDeviceTester.Devices.Pd;

internal static class PdProtocol
{
    public const int MaxPdChannel = 33;

    public static double RawToDbm(short raw) => raw / 100.0;

    public static bool TryParsePdCount(string text, out int pdCount)
    {
        pdCount = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var match = Regex.Match(text, @"PD\s*Count\s*:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var count) || count < 1)
            return false;

        pdCount = Math.Min(count, MaxPdChannel);
        return true;
    }

    public static IReadOnlyList<PdPowerReading> ParsePowers(byte[] payload)
    {
        if (payload.Length == 0 || payload.Length % 2 != 0)
            throw new InvalidDataException($"PD 功率负载长度无效: {payload.Length} 字节");

        var result = new List<PdPowerReading>(payload.Length / 2);
        for (var offset = 0; offset < payload.Length; offset += 2)
        {
            var channel = offset / 2;
            var raw = BitConverter.ToInt16(payload, offset);
            result.Add(new PdPowerReading(channel, raw, RawToDbm(raw)));
        }
        return result;
    }
}

internal sealed record PdUsbIdentity(
    string InstanceId,
    string SerialNumber,
    string Manufacturer,
    string Description)
{
    public string DisplayName =>
        $"{(string.IsNullOrWhiteSpace(SerialNumber) ? InstanceId : SerialNumber)} — {Description}";
}

internal sealed record PdMfgInfo(string Text, int ChannelCount, int TransferredBytes);

internal sealed record PdPowerReading(int ChannelIndex, short Raw, double PowerDbm)
{
    public int Channel => ChannelIndex + 1;
    public string RawHex => $"0x{unchecked((ushort)Raw):X4}";
}
