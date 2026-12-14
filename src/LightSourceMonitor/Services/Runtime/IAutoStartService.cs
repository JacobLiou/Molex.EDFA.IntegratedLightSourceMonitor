namespace LightSourceMonitor.Services.Runtime;

/// <summary>
/// 开机自启与看门狗生命周期管理：HKCU Run 注册表键指向看门狗进程，
/// 由看门狗在用户登录后拉起并守护主程序。
/// </summary>
public interface IAutoStartService
{
    /// <summary>开机自启是否已启用（HKCU Run 键存在）。</summary>
    bool IsAutoStartEnabled();

    /// <summary>看门狗进程当前是否在运行。</summary>
    bool IsWatchdogRunning();

    /// <summary>启用开机自启：写 Run 键并立即启动看门狗守护。</summary>
    bool TryEnable(out string message);

    /// <summary>禁用开机自启：停止看门狗（停止标记 → 等待 → 强杀兜底）并删除 Run 键。</summary>
    bool TryDisable(out string message);
}
