using System.Runtime.CompilerServices;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Tests.TestHelpers;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>
/// 测试程序集模块初始化：在所有测试前为 L10n 门面配置中文假词典。
/// 生产代码中 L10n 由 App.OnStartup 注入；测试进程无 WPF Application，
/// 走门面的被测路径（DriverSettings / WavelengthServiceSettings / AlarmService / TmsUploadService）因此取到中文值，
/// 与既有断言一致。
/// </summary>
internal static class TestModuleInitializer
{
    [ModuleInitializer]
    internal static void ConfigureLocalization() =>
        L10n.Configure(new FakeLocalizationService());
}
