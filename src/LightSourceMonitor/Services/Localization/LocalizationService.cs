using System.IO;
using System.Text.Json;
using System.Windows;
using LightSourceMonitor.Helpers;
using Serilog;

namespace LightSourceMonitor.Services.Localization;

/// <summary>UI 外观配置，对应 <c>config/UiConfig.json</c>（与采集 / 邮件 / TMS 等业务配置分离）。</summary>
public class UiConfig
{
    /// <summary>界面语言（"zh-CN" / "en-US"）。null / 空 = 跟随操作系统。</summary>
    public string? Language { get; set; }
}

/// <summary>
/// 本地化服务实现：
/// - 词典加载——Strings.zh-CN.xaml 恒为基础，目标语言词典后合并覆盖（缺键自动回退中文，缺失键再回退 key 本身）；
/// - 热切换——替换 Application.Resources.MergedDictionaries 中的字符串词典与 HandyControl 语言词典，
///   全部 DynamicResource 即时生效（无需重启）；
/// - 取词快照——加载时抽取字符串到不可变 Dictionary（引用原子替换），后台线程（邮件 / TMS）可安全调用；
/// - 持久化——config/UiConfig.json，异步落盘不阻塞 UI。
/// </summary>
public sealed class LocalizationService : ILocalizationService
{
    public const string DefaultLanguage = "zh-CN";
    public const string UiConfigFileName = "UiConfig.json";

    private const string StringsSourceMarker = "/Resources/Strings/";
    private const string HcLanguageSourceMarker = "HandyControl;component/Themes/Language.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly Dictionary<string, string> _fallbackStrings = new(StringComparer.Ordinal);
    private volatile Dictionary<string, string> _currentStrings = new(StringComparer.Ordinal);
    private string _currentLanguage = DefaultLanguage;

    public IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
        new[]
        {
            new LanguageOption("zh-CN", "中文（简体）"),
            new LanguageOption("en-US", "English")
        };

    public string CurrentLanguage => _currentLanguage;

    public event EventHandler? LanguageChanged;

    public void Initialize()
    {
        var language = ResolveSupported(TryReadConfiguredLanguage())
                       ?? ResolveSupported(DetectOsLanguage())
                       ?? DefaultLanguage;
        ApplyLanguage(language);
    }

    public void SetLanguage(string languageCode, bool persist = true)
    {
        var language = ResolveSupported(languageCode);
        if (language == null)
        {
            Log.Warning("Unsupported language code requested: {Code}", languageCode);
            return;
        }

        if (language == _currentLanguage)
            return;

        ApplyLanguage(language);

        if (persist)
            PersistLanguageAsync(language).SafeFireAndForget(nameof(LocalizationService));

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string GetString(string key)
    {
        if (_currentStrings.TryGetValue(key, out var value))
            return value;
        if (_fallbackStrings.TryGetValue(key, out var fallback))
            return fallback;
        Log.Warning("Localization key missing: {Key} (language={Language})", key, _currentLanguage);
        return key;
    }

    public string GetFormat(string key, params object?[] args)
    {
        var format = GetString(key);
        try
        {
            return string.Format(format, args);
        }
        catch (FormatException)
        {
            Log.Warning("Localization format placeholders mismatch: {Key}", key);
            return format;
        }
    }

    // ── 内部 ─────────────────────────────────────────────────────────

    private void ApplyLanguage(string language)
    {
        var zhDict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/LightSourceMonitor;component/Resources/Strings/Strings.zh-CN.xaml")
        };
        ExtractInto(zhDict, _fallbackStrings);

        // 合并顺序决定查找优先级：后加入者覆盖先加入者 → zh 基础 + 目标语言覆盖
        var dictionaries = new List<ResourceDictionary> { zhDict };
        var strings = new Dictionary<string, string>(_fallbackStrings, StringComparer.Ordinal);

        if (language != DefaultLanguage)
        {
            var langDict = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/LightSourceMonitor;component/Resources/Strings/Strings.{language}.xaml")
            };
            ExtractInto(langDict, strings);
            dictionaries.Add(langDict);
        }

        // HandyControl 内置词条走 resx（HandyControl.Properties.Langs.Lang.Culture）：
        // 本包仅内置中文资源（zh-CN 即默认）；en-US 无卫星包时回退中文。
        // 应用内不再使用 HC MessageBox（按钮文案不可控），HC 文案实际不出现在界面上。
        try
        {
            HandyControl.Properties.Langs.Lang.Culture = new System.Globalization.CultureInfo(language);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to set HandyControl Lang culture for {Language}", language);
        }

        var merged = Application.Current.Resources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var source = merged[i].Source?.OriginalString;
            if (source == null)
                continue;
            if (source.Contains(StringsSourceMarker, StringComparison.Ordinal)
                || source.Contains(HcLanguageSourceMarker, StringComparison.Ordinal))
                merged.RemoveAt(i);
        }

        foreach (var dict in dictionaries)
            merged.Add(dict);

        _currentStrings = strings;
        _currentLanguage = language;
        Log.Information("UI language applied: {Language}", language);
    }

    private static void ExtractInto(ResourceDictionary source, Dictionary<string, string> target)
    {
        foreach (var keyObj in source.Keys)
        {
            if (keyObj is string key && source[key] is string value)
                target[key] = value;
        }
    }

    private string? ResolveSupported(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        return SupportedLanguages.FirstOrDefault(l =>
            string.Equals(l.Code, code.Trim(), StringComparison.OrdinalIgnoreCase))?.Code;
    }

    private static string DetectOsLanguage()
    {
        var name = Thread.CurrentThread.CurrentUICulture.Name;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return "zh-CN";
        return "en-US";
    }

    private static string? TryReadConfiguredLanguage()
    {
        try
        {
            var path = UiConfigPath();
            if (!File.Exists(path))
                return null;
            var config = JsonSerializer.Deserialize<UiConfig>(File.ReadAllText(path), JsonOptions);
            return config?.Language;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read {File}; falling back to OS language", UiConfigFileName);
            return null;
        }
    }

    private static async Task PersistLanguageAsync(string language)
    {
        try
        {
            var path = UiConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            UiConfig config;
            if (File.Exists(path))
            {
                config = JsonSerializer.Deserialize<UiConfig>(await File.ReadAllTextAsync(path), JsonOptions) ?? new UiConfig();
            }
            else
            {
                config = new UiConfig();
            }

            config.Language = language;

            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(config, JsonOptions));
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to persist UI language: {Language}", language);
        }
    }

    private static string UiConfigPath() =>
        Path.Combine(AppContext.BaseDirectory, "config", UiConfigFileName);
}
