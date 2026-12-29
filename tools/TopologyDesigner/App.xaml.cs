using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace TopologyDesigner;

public partial class App : Application
{
    // 诊断日志（独立工具无 Serilog 依赖；文本日志足够排查）
    private static readonly string LogPath =
        Path.Combine(AppContext.BaseDirectory, "designer.log");

    public static void Log(string message)
    {
        try { File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}"); }
        catch { /* ignore */ }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log($"DISPATCHER UNHANDLED: {args.Exception}");
            args.Handled = true; // 记录后继续运行，不让诊断场景丢失窗口
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log($"APPDOMAIN UNHANDLED: {args.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, args) =>
            Log($"TASK UNOBSERVED: {args.Exception}");

        Log($"startup args: {string.Join(" | ", e.Args)}");
        base.OnStartup(e);

        var window = new MainWindow(e.Args);
        window.Show();
        Log("main window shown");

        if (e.Args.Contains("--baseline-selftest", StringComparer.OrdinalIgnoreCase))
        {
            window.SelfTestMode = true;
            var failures = window.RunBaselineSelfTest();
            Log($"baseline selftest exit code: {failures}");
            Shutdown(failures == 0 ? 0 : 1);
        }
        // --selftest：合成路由事件验证拖拽/容器交互（自动化环境桌面可能锁定，无法真实鼠标）
        else if (e.Args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            window.SelfTestMode = true;
            var failures = window.RunSelfTest();
            Log($"selftest exit code: {failures}");
            Shutdown(failures == 0 ? 0 : 1);
        }
    }
}
