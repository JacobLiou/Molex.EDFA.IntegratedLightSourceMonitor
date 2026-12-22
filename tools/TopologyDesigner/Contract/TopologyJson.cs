using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopologyDesigner.Contract;

/// <summary>
/// 拓扑 JSON 序列化与原子写盘——口径必须与主工程 RuntimeJsonConfigService 一致：
/// camelCase 写 + 大小写不敏感读 + 枚举 camelCase 字符串（口径混用会静默反序列化为空对象）。
/// 写盘原子性同源：tmp + File.Replace（防写坏）。
/// </summary>
public static class TopologyJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static TopologySettings Load(string path)
    {
        var settings = JsonSerializer.Deserialize<TopologySettings>(File.ReadAllText(path), Options)
            ?? new TopologySettings();
        settings.NormalizeToV2();
        return settings;
    }

    public static void Save(string path, TopologySettings settings)
    {
        settings.Version = 2;
        var tmp = path + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            throw;
        }
    }
}
