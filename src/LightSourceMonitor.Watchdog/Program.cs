using System.Diagnostics;
using System.Globalization;

namespace LightSourceMonitor.Watchdog;

/// <summary>
/// 集成光源监控看门狗：拉起并守护 LightSourceMonitor.exe。
/// 守护语义：
/// - 崩溃 / 异常退出（退出码非 0，含看门狗拉起后被单实例拦截的码 3 之外的失败）→ 自动重启（限流）；
/// - 正常退出（退出码 0，用户主动退出）→ 空闲待命不重启；若 30s 内出现后继实例（「应用并重启」交接）则继续接管；
/// - 退出码 3（主程序单实例拦截）→ 下轮轮询接管已存在的实例，不视为崩溃；
/// - 心跳超时（进程存活但冻结）→ 强杀并重启；
/// - 重启风暴抑制：1 小时内重启超 6 次进入 30 分钟冷却；
/// - logs/watchdog.stop 文件存在 → 自删除并退出（设置页关闭自启时写入）。
/// 心跳超时用 Environment.TickCount64 单调时钟判定，不受系统时间跳变（NTP 校时）影响。
/// </summary>
internal static class Program
{
    private const string WatchdogMutexName = @"Local\LightSourceMonitor.Watchdog";
    private const string AppProcessName = "LightSourceMonitor";
    private const string AppExeFileName = "LightSourceMonitor.exe";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HeartbeatStaleThreshold = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan SpawnGracePeriod = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan StormWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan StormCooldown = TimeSpan.FromMinutes(30);
    private const int MaxRestartsPerStormWindow = 6;
    private static readonly TimeSpan CleanExitSuccessorWait = TimeSpan.FromSeconds(30);

    private static readonly string BaseDir = AppContext.BaseDirectory;
    private static readonly string AppExePath = Path.Combine(BaseDir, AppExeFileName);
    private static readonly string LogDir = Path.Combine(BaseDir, "logs");
    private static readonly string HeartbeatPath = Path.Combine(LogDir, "heartbeat.txt");
    private static readonly string StopFlagPath = Path.Combine(LogDir, "watchdog.stop");

    private static readonly List<long> RestartTicks = [];

    private static Process? _app;
    private static bool _spawnedByWatchdog;   // 当前实例是否由看门狗拉起
    private static long _appWatchStartTick;   // 开始跟踪当前实例的时刻（TickCount64）
    private static bool _userQuit;            // 观察到正常退出且无后继 → 空闲不重启
    private static long _cooldownUntilTick;   // 重启风暴冷却截止时刻
    private static bool _cooldownLogged;
    private static bool _stopRequested;

    // 心跳内容最后一次变化时刻（单调时钟）
    private static string _lastHeartbeat = "";
    private static long _lastHeartbeatChangeTick;

    private static int Main()
    {
        // 看门狗自身单实例：Run 键自启与设置页手动启动竞争时，后启动者直接退出
        using var mutex = new Mutex(true, WatchdogMutexName, out var createdNew);
        if (!createdNew)
            return 0;

        Directory.CreateDirectory(LogDir);
        Log("=== 看门狗启动 ===");

        if (!File.Exists(AppExePath))
        {
            Log($"FATAL: 找不到主程序 {AppExePath}，看门狗退出");
            return 1;
        }

        try
        {
            RunLoop();
        }
        catch (Exception ex)
        {
            Log($"FATAL: 看门狗主循环异常: {ex}");
            return 1;
        }

        Log("=== 看门狗退出 ===");
        return 0;
    }

    private static void RunLoop()
    {
        while (true)
        {
            CheckStopFlag();
            if (_stopRequested)
                return;

            var now = Environment.TickCount64;

            if (_app == null)
                DiscoverOrStartApp(now);
            else if (IsExited(_app))
                HandleAppExit(now);
            else
                TrackRunningApp(now);

            Thread.Sleep(PollInterval);
        }
    }

    // ── 主程序未运行：接管已有实例，或按需拉起 ─────────────────────

    private static void DiscoverOrStartApp(long now)
    {
        var found = FindAppProcess();
        if (found != null)
        {
            Adopt(found, now, spawned: false);
            return;
        }

        if (_userQuit)
            return; // 用户主动退出，不重启

        StartApp(now);
    }

    private static void StartApp(long now)
    {
        if (now < _cooldownUntilTick)
        {
            if (!_cooldownLogged)
            {
                Log($"重启风暴冷却中，暂停拉起（剩余 {(int)((_cooldownUntilTick - now) / 1000)}s）");
                _cooldownLogged = true;
            }
            return;
        }

        try
        {
            var p = Process.Start(new ProcessStartInfo(AppExePath) { UseShellExecute = true });
            if (p == null)
            {
                Log("Process.Start 返回 null，下轮重试");
                return;
            }

            RegisterRestart(now);
            Adopt(p, now, spawned: true);
        }
        catch (Exception ex)
        {
            Log($"拉起主程序失败: {ex.Message}");
        }
    }

    private static void Adopt(Process p, long now, bool spawned)
    {
        _app = p;
        _spawnedByWatchdog = spawned;
        _appWatchStartTick = now;
        _userQuit = false;
        _lastHeartbeat = ReadHeartbeat();
        _lastHeartbeatChangeTick = now;

        try
        {
            Log(spawned ? $"已拉起主程序 (pid {p.Id})" : $"已接管运行中的主程序 (pid {p.Id})");
        }
        catch
        {
            // 进程极快退出时 p.Id 可能抛异常，忽略
        }
    }

    // ── 主程序已退出：按退出码分类处理 ─────────────────────────────

    private static void HandleAppExit(long now)
    {
        var pid = TryGetPid(_app);
        var code = TryReadExitCode(_app);
        Log($"主程序已退出 (pid {pid ?? -1}, exitCode={(code?.ToString() ?? "未知")})");
        _app = null;

        if (code == 0)
        {
            // 正常退出：等待后继实例（「应用并重启」交接）；无后继视为用户主动退出
            if (WaitForSuccessor())
                return;
            _userQuit = true;
            Log("主程序正常退出且无后继 → 空闲待命（不自动重启）");
        }

        // 退出码 3（单实例拦截）：已有实例在运行，下轮轮询直接接管；
        // 其余非 0 / 未知 → 下轮 DiscoverOrStartApp 走重启（限流）
    }

    private static bool WaitForSuccessor()
    {
        var deadline = Environment.TickCount64 + (long)CleanExitSuccessorWait.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            CheckStopFlag();
            if (_stopRequested)
                return false;

            var found = FindAppProcess();
            if (found != null)
            {
                Adopt(found, Environment.TickCount64, spawned: false);
                Log($"后继实例出现 (pid {TryGetPid(found) ?? -1})，继续守护");
                return true;
            }

            Thread.Sleep(1000);
        }
        return false;
    }

    // ── 主程序运行中：心跳挂起检测 ─────────────────────────────────

    private static void TrackRunningApp(long now)
    {
        var content = ReadHeartbeat();
        if (!string.Equals(content, _lastHeartbeat, StringComparison.Ordinal))
        {
            _lastHeartbeat = content;
            _lastHeartbeatChangeTick = now;
        }

        // 看门狗拉起后的宽限期内不做挂起检测（等待程序完成启动）
        if (_spawnedByWatchdog && now - _appWatchStartTick < (long)SpawnGracePeriod.TotalMilliseconds)
            return;

        if (now - _lastHeartbeatChangeTick > (long)HeartbeatStaleThreshold.TotalMilliseconds)
        {
            var pid = TryGetPid(_app) ?? -1;
            Log($"心跳超过 {(int)HeartbeatStaleThreshold.TotalSeconds}s 未更新，判定挂起，强制结束主程序 (pid {pid}) 并重启");
            KillApp();
        }
    }

    // ── 进程查找 / 退出码 / 停止标记 ───────────────────────────────

    private static Process? FindAppProcess()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(AppProcessName))
            {
                if (MatchesTargetPath(p))
                    return p;

                // 路径校验失败（权限 / 位数差异）时回退按进程名匹配
                if (!CanReadModulePath(p))
                    return p;

                // 可读路径但不匹配（如别处运行的开发版）→ 忽略
                p.Dispose();
            }
        }
        catch
        {
            // 枚举失败（罕见）→ 本轮视为未找到
        }
        return null;
    }

    private static bool MatchesTargetPath(Process p)
    {
        try
        {
            var path = p.MainModule?.FileName;
            return !string.IsNullOrEmpty(path)
                && string.Equals(Path.GetFullPath(path), Path.GetFullPath(AppExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool CanReadModulePath(Process p)
    {
        try
        {
            _ = p.MainModule?.FileName;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void KillApp()
    {
        try
        {
            _app?.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            Log($"结束主程序失败: {ex.Message}");
        }
    }

    private static void CheckStopFlag()
    {
        if (_stopRequested || !File.Exists(StopFlagPath))
            return;

        _stopRequested = true;
        try
        {
            File.Delete(StopFlagPath);
        }
        catch
        {
            // 删除失败不影响退出
        }
        Log("收到停止标记 (logs/watchdog.stop)，看门狗退出");
    }

    // ── 重启风暴抑制 ───────────────────────────────────────────────

    private static void RegisterRestart(long now)
    {
        RestartTicks.Add(now);
        RestartTicks.RemoveAll(t => now - t > (long)StormWindow.TotalMilliseconds);

        if (RestartTicks.Count < MaxRestartsPerStormWindow)
            return;

        _cooldownUntilTick = now + (long)StormCooldown.TotalMilliseconds;
        _cooldownLogged = false;
        RestartTicks.Clear();
        Log($"重启风暴抑制：{StormWindow.TotalHours:0} 小时内重启 {MaxRestartsPerStormWindow} 次，冷却 {StormCooldown.TotalMinutes:0} 分钟");
    }

    // ── 基础设施 ───────────────────────────────────────────────────

    private static bool IsExited(Process p)
    {
        try
        {
            return p.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static int? TryReadExitCode(Process? p)
    {
        if (p == null)
            return null;
        try
        {
            p.WaitForExit(2000);
            return p.ExitCode;
        }
        catch
        {
            return null;
        }
    }

    private static int? TryGetPid(Process? p)
    {
        try
        {
            return p?.Id;
        }
        catch
        {
            return null;
        }
    }

    private static string ReadHeartbeat()
    {
        try
        {
            return File.Exists(HeartbeatPath) ? File.ReadAllText(HeartbeatPath) : "";
        }
        catch
        {
            return "";
        }
    }

    private static void Log(string message)
    {
        try
        {
            var line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} {message}";
            File.AppendAllText(
                Path.Combine(LogDir, $"watchdog-{DateTime.Now:yyyyMMdd}.txt"),
                line + Environment.NewLine);
        }
        catch
        {
            // 日志失败不影响守护
        }
    }
}
