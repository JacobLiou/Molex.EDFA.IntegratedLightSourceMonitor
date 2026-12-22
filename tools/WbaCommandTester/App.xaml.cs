using System.Threading;
using System.Windows;

namespace WbaCommandTester;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 单实例：多实例同时点「全部验证」会并发占用同一串口，造成帧错乱
        _singleInstanceMutex = new Mutex(true, "WbaCommandTester_SingleInstance", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("WBA 指令验证工具已在运行（防止多实例并发占用同一串口）。",
                "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
