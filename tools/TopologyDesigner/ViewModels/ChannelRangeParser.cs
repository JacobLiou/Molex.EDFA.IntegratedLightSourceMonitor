using System.Globalization;
using System.Text.RegularExpressions;

namespace TopologyDesigner.ViewModels;

public sealed record ChannelRangeParseResult
{
    public IReadOnlyList<int> Channels { get; init; } = Array.Empty<int>();
    public string? Error { get; init; }
    public int? ErrorPosition { get; init; }
    public bool IsValid => Error is null;
}

public static partial class ChannelRangeParser
{
    public static ChannelRangeParseResult Parse(string? text, int maxChannel)
    {
        var channels = new SortedSet<int>();
        if (string.IsNullOrWhiteSpace(text))
            return new ChannelRangeParseResult { Channels = channels.ToArray() };
        if (maxChannel < 1)
            return Error("设备未提供通道清单", 1);

        var tokenStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not (',' or '，' or ';' or '；'))
                continue;
            var raw = text.Substring(tokenStart, i - tokenStart);
            var token = raw.Trim();
            var start = tokenStart + raw.IndexOf(token, StringComparison.Ordinal);
            if (token.Length == 0)
                return Error("空通道片段", tokenStart + 1);

            var match = ChannelTokenRegex().Match(token);
            if (!match.Success)
                return Error($"无法解析通道片段 '{token}'", start + 1);
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                || match.Groups[2].Success && !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return Error($"通道编号超出整数范围 '{token}'", start + 1);
            }

            var last = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : first;
            if (first < 1 || last < 1)
                return Error("通道编号必须 ≥ 1", start + 1);
            if (last < first)
                return Error($"区间起点 {first} 大于终点 {last}", start + token.IndexOf('-') + 1);
            if (first > maxChannel || last > maxChannel)
            {
                var invalid = first > maxChannel ? first : last;
                return Error($"CH{invalid} 超出设备通道范围 1～{maxChannel}", start + 1);
            }

            for (var channel = first; ; channel++)
            {
                channels.Add(channel);
                if (channel == last)
                    break;
            }
            tokenStart = i + 1;
        }

        return new ChannelRangeParseResult { Channels = channels.ToArray() };
    }

    public static string Format(IEnumerable<int> channels)
    {
        var ordered = channels.Where(c => c >= 1).Distinct().OrderBy(c => c).ToList();
        if (ordered.Count == 0)
            return "";
        var parts = new List<string>();
        var start = ordered[0];
        var previous = start;
        for (var i = 1; i <= ordered.Count; i++)
        {
            if (i < ordered.Count && ordered[i] == previous + 1)
            {
                previous = ordered[i];
                continue;
            }
            parts.Add(start == previous ? $"{start}" : $"{start}-{previous}");
            if (i < ordered.Count)
            {
                start = ordered[i];
                previous = start;
            }
        }
        return string.Join(",", parts);
    }

    private static ChannelRangeParseResult Error(string message, int position) => new()
    {
        Error = $"位置 {position}：{message}",
        ErrorPosition = position
    };

    [GeneratedRegex("^(\\d+)(?:\\s*-\\s*(\\d+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelTokenRegex();
}
