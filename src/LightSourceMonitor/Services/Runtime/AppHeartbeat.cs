using System.IO;

namespace LightSourceMonitor.Services.Runtime;

/// <summary>
/// 进程存活心跳：覆写 <c>logs/heartbeat.txt</c>（ISO 时间戳 + PID），供看门狗检测挂起。
/// 独立定时器（30s），不依赖采集循环——GUI 页面「设备诊断」暂停采集期间心跳照常，
/// 不会误触发看门狗强杀。CLI 模式（--diag / --scan）同样心跳，避免被误判挂起。
/// 不进 DI：CLI 模式不启动 host，DI hosted service 覆盖不到全模式。
/// </summary>
public static class AppHeartbeat
{
    private const int IntervalMs = 30_000;

    private static readonly string HeartbeatPath =
        Path.Combine(AppContext.BaseDirectory, "logs", "heartbeat.txt");

    private static Timer? _timer;

    /// <summary>启动心跳（幂等）：立即写一次，随后按固定间隔覆写。</summary>
    public static void Start()
    {
        if (_timer != null)
            return;

        Write();
        _timer = new Timer(_ => Write(), null, IntervalMs, IntervalMs);
    }

    /// <summary>停止心跳（进程退出前调用，非必须）。</summary>
    public static void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private static void Write()
    {
        try
        {
            var dir = Path.GetDirectoryName(HeartbeatPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(HeartbeatPath,
                $"{DateTimeOffset.Now:O}{Environment.NewLine}pid={Environment.ProcessId}{Environment.NewLine}");
        }
        catch
        {
            // 心跳写失败不影响主流程；持续失败由看门狗的挂起检测（含风暴抑制）兜底
        }
    }
}
