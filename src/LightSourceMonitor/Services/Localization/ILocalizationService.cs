namespace LightSourceMonitor.Services.Localization;

/// <summary>可选语言项：Code 为语言代码（zh-CN / en-US），DisplayName 以该语言自身书写（不参与翻译）。</summary>
public sealed record LanguageOption(string Code, string DisplayName);

/// <summary>
/// 本地化服务：管理 Strings.*.xaml 资源字典的热切换（DynamicResource 即时生效）
/// 与 C# 侧取词（GetString / GetFormat）。语言选择持久化于 <c>config/UiConfig.json</c>。
/// </summary>
public interface ILocalizationService
{
    /// <summary>当前语言代码（zh-CN / en-US）。</summary>
    string CurrentLanguage { get; }

    /// <summary>受支持语言（固定顺序，供设置页下拉展示）。</summary>
    IReadOnlyList<LanguageOption> SupportedLanguages { get; }

    /// <summary>语言切换后触发（UI 线程）；ViewModel 据此重建本地化文本、MainViewModel 据此重建页面缓存。</summary>
    event EventHandler? LanguageChanged;

    /// <summary>取词：当前语言缺失时回退 zh-CN，再缺失返回 key 本身（并记录警告日志）。</summary>
    string GetString(string key);

    /// <summary>取带占位符的格式串并填充：GetFormat("A.B", x) ⇒ string.Format(GetString("A.B"), x)。</summary>
    string GetFormat(string key, params object?[] args);

    /// <summary>启动初始化：读取 config/UiConfig.json，未配置时跟随操作系统语言；仅应用，不落盘。</summary>
    void Initialize();

    /// <summary>切换语言并热更新全部 DynamicResource；persist=true 时异步写入 config/UiConfig.json。</summary>
    void SetLanguage(string languageCode, bool persist = true);
}
