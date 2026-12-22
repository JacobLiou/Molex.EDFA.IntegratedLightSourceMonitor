using System.IO;
using System.Text.Json;

namespace TopologyDesigner.Contract;

/// <summary>
/// 设备清单离线快照：SN 候选（属性面板下拉 / 悬空引用校验）+ 每 SN 通道数（连线通道选择）。
/// 来源优先级与主程序 App.xaml.cs 一致：config/DriverConfig.json（向导产物）→ appsettings.json Driver 节。
/// </summary>
public sealed class TopologyDeviceDirectory
{
    public static TopologyDeviceDirectory Empty { get; } = new();

    public IReadOnlyList<string> PdSns { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<string> WbaSns { get; private init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, int> ChannelCountBySn { get; private init; } =
        new Dictionary<string, int>();

    public string? SourcePath { get; private init; }

    /// <summary>加载设备清单：优先向导产物 DriverConfig.json，否则 appsettings.json 的 Driver 节。</summary>
    public static TopologyDeviceDirectory Load(string? driverConfigPath, string? appSettingsPath)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        // appsettings.json 常含注释与尾随逗号（.NET 配置系统容忍）——原始 JsonDocument 默认不容忍，必须显式开启
        var docOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        if (!string.IsNullOrWhiteSpace(driverConfigPath) && File.Exists(driverConfigPath))
        {
            var loaded = TryLoad(File.ReadAllText(driverConfigPath), options);
            if (loaded is not null)
                return loaded.WithSource(driverConfigPath);
        }

        if (!string.IsNullOrWhiteSpace(appSettingsPath) && File.Exists(appSettingsPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(appSettingsPath), docOptions);
                if (doc.RootElement.TryGetProperty("Driver", out var driverSection))
                {
                    var loaded = TryLoad(driverSection.GetRawText(), options);
                    if (loaded is not null)
                        return loaded.WithSource(appSettingsPath);
                }
            }
            catch (Exception)
            {
                // 解析失败 → 视为未提供设备清单（SN 自由输入 + 引用校验降级警告）
            }
        }

        return Empty;
    }

    /// <summary>相对拓扑布局文件的自动发现：同目录 DriverConfig.json → 同目录/上级 appsettings.json。</summary>
    public static TopologyDeviceDirectory Discover(string topologyFilePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(topologyFilePath));
        if (string.IsNullOrEmpty(dir))
            return Empty;

        var candidates = new[]
        {
            Path.Combine(dir, "DriverConfig.json"),
            Path.Combine(dir, "appsettings.json"),
            Path.Combine(dir, "..", "appsettings.json"),
            Path.Combine(dir, "..", "..", "appsettings.json"),
        };

        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate))
                continue;
            if (candidate.EndsWith("DriverConfig.json", StringComparison.OrdinalIgnoreCase))
                return Load(candidate, null);
            return Load(null, candidate);
        }

        return Empty;
    }

    private static TopologyDeviceDirectory? TryLoad(string json, JsonSerializerOptions options)
    {
        try
        {
            var file = JsonSerializer.Deserialize<DriverFile>(json, options);
            if (file is null)
                return null;

            var channelCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var pdSns = new List<string>();
            foreach (var device in file.Devices.Where(d => d.Enabled))
            {
                if (string.IsNullOrWhiteSpace(device.DeviceSN))
                    continue;
                pdSns.Add(device.DeviceSN);
                channelCounts[device.DeviceSN] = device.Channels?.Count ?? 0;
            }

            var wbaSns = file.WbaDevices
                .Where(d => d.Enabled && !string.IsNullOrWhiteSpace(d.DeviceSN))
                .Select(d => d.DeviceSN)
                .ToList();

            return new TopologyDeviceDirectory
            {
                PdSns = pdSns,
                WbaSns = wbaSns,
                ChannelCountBySn = channelCounts
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private TopologyDeviceDirectory WithSource(string path) => new()
    {
        PdSns = PdSns,
        WbaSns = WbaSns,
        ChannelCountBySn = ChannelCountBySn,
        SourcePath = path
    };

    // 只取所需字段的窄视图（不复制完整 DriverSettings——工具只关心 SN 与通道数）
    private sealed class DriverFile
    {
        public List<PdDeviceSection> Devices { get; set; } = new();
        public List<WbaDeviceSection> WbaDevices { get; set; } = new();
    }

    private sealed class PdDeviceSection
    {
        public string DeviceSN { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public List<object>? Channels { get; set; }
    }

    private sealed class WbaDeviceSection
    {
        public string DeviceSN { get; set; } = "";
        public bool Enabled { get; set; } = true;
    }
}
