using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace LightSourceMonitor.Services.Runtime;

/// <summary>
/// 开机自启管理：HKCU\Software\Microsoft\Windows\CurrentVersion\Run 的
/// "LightSourceMonitor" 值指向看门狗 exe（无需管理员权限，当前用户登录后自启），
/// 由看门狗负责拉起并守护主程序（崩溃重启 / 挂起强杀 / 风暴抑制）。
/// </summary>
public sealed class AutoStartService : IAutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LightSourceMonitor";
    private const string WatchdogProcessName = "LightSourceMonitor.Watchdog";
    private static readonly TimeSpan StopWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly string WatchdogExePath =
        Path.Combine(AppContext.BaseDirectory, "LightSourceMonitor.Watchdog.exe");

    private static readonly string LogDir = Path.Combine(AppContext.BaseDirectory, "logs");
    private static readonly string StopFlagPath = Path.Combine(LogDir, "watchdog.stop");

    private readonly ILogger<AutoStartService> _logger;

    public AutoStartService(ILogger<AutoStartService> logger)
    {
        _logger = logger;
    }

    public bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) != null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read autostart Run key");
            return false;
        }
    }

    public bool IsWatchdogRunning() => FindWatchdogProcesses().Count > 0;

    public bool TryEnable(out string message)
    {
        if (!File.Exists(WatchdogExePath))
        {
            message = Services.Localization.L10n.GetFormat("AutoStart.WatchdogMissing", WatchdogExePath);
            return false;
        }

        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                key.SetValue(RunValueName, $"\"{WatchdogExePath}\"");
            }

            if (!IsWatchdogRunning())
            {
                Process.Start(new ProcessStartInfo(WatchdogExePath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                _logger.LogInformation("Watchdog started: {Path}", WatchdogExePath);
            }

            message = Services.Localization.L10n.Get("AutoStart.Enabled");
            _logger.LogInformation("Autostart enabled (Run key -> watchdog)");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enable autostart");
            message = Services.Localization.L10n.GetFormat("AutoStart.EnableFailed", ex.Message);
            return false;
        }
    }

    public bool TryDisable(out string message)
    {
        try
        {
            StopWatchdog();

            using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
            {
                key?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            message = Services.Localization.L10n.Get("AutoStart.Disabled");
            _logger.LogInformation("Autostart disabled (Run key removed, watchdog stopped)");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to disable autostart");
            message = Services.Localization.L10n.GetFormat("AutoStart.DisableFailed", ex.Message);
            return false;
        }
    }

    /// <summary>停止看门狗：写停止标记 → 等待退出 → 超时强杀兜底。</summary>
    private void StopWatchdog()
    {
        var processes = FindWatchdogProcesses();
        if (processes.Count == 0)
            return;

        try
        {
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(StopFlagPath, $"{DateTimeOffset.Now:O}\n");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write watchdog stop flag");
        }

        var deadline = DateTime.UtcNow + StopWaitTimeout;
        while (DateTime.UtcNow < deadline && FindWatchdogProcesses().Count > 0)
            Thread.Sleep(500);

        foreach (var p in FindWatchdogProcesses())
        {
            try
            {
                p.Kill(entireProcessTree: true);
                _logger.LogWarning("Watchdog did not exit in time; killed (pid {Pid})", p.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to kill watchdog (pid {Pid})", p.Id);
            }
            finally
            {
                p.Dispose();
            }
        }

        foreach (var p in processes)
            p.Dispose();
    }

    private static List<Process> FindWatchdogProcesses()
    {
        var result = new List<Process>();
        try
        {
            foreach (var p in Process.GetProcessesByName(WatchdogProcessName))
            {
                // 尽力校验路径（x86 主进程读 x64 看门狗模块可能失败 → 回退按进程名匹配）
                try
                {
                    var path = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path)
                        && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(WatchdogExePath), StringComparison.OrdinalIgnoreCase))
                    {
                        p.Dispose();
                        continue;
                    }
                }
                catch
                {
                    // 模块路径不可读 → 按进程名匹配（专用工控机进程名唯一）
                }
                result.Add(p);
            }
        }
        catch
        {
            // 枚举失败视为未运行
        }
        return result;
    }
}
