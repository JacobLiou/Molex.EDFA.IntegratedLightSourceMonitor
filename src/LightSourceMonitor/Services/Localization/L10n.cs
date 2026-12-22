namespace LightSourceMonitor.Services.Localization;

/// <summary>
/// 本地化静态门面：供 XAML 转换器、无 DI 的模型（诊断报告 / 早期 CLI 路径）取词。
/// 由 LocalizationService 在启动时注入实例；未注入时退回 key 本身（安全降级）。
/// </summary>
public static class L10n
{
    private static volatile ILocalizationService? _instance;

    public static void Configure(ILocalizationService service) => _instance = service;

    public static string Get(string key) => _instance?.GetString(key) ?? key;

    public static string GetFormat(string key, params object?[] args) =>
        _instance != null ? _instance.GetFormat(key, args) : key;
}
