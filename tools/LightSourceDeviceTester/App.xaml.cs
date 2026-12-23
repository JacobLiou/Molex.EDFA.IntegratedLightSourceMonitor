using System.Threading;
using System.Windows;

namespace LightSourceDeviceTester;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 单实例：防止多实例并发访问同一串口、USB 或 UDL 引擎
        _singleInstanceMutex = new Mutex(true, "LightSourceDeviceTester_SingleInstance", out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            MessageBox.Show("光源设备调试工具已在运行（防止多实例并发访问硬件）。",
                "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        if (e.Args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            var failures = SelfTest.Run();
            foreach (var failure in failures)
                Console.Error.WriteLine(failure);
            Shutdown(failures.Count == 0 ? 0 : 1);
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
            _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
