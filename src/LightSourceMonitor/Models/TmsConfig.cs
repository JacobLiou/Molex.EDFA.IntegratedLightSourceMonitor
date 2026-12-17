namespace LightSourceMonitor.Models;

/// <summary>TMS 上报配置，对应 <c>config/TmsConfig.json</c>。</summary>
public class TmsConfig
{
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int UploadIntervalSec { get; set; } = 300;
    public bool IsEnabled { get; set; }

    /// <summary>
    /// TMS 模式：<c>Simulated</c>（mock，不出网——模拟上传成功并推进游标，用于无服务端演示/开发）
    /// | <c>Rest</c>（真实 HTTP 上传）。缺省/未知值按 Simulated（安全默认，不触网）。
    /// </summary>
    public string Mode { get; set; } = "Simulated";

    // ── 同步游标（简单版：按自增 Id 推进，无逐条断点标记）─────────────────────
    // 语义：每轮取 Id > 游标的记录批量上传；成功推进游标并持久化（重启不重传历史）；
    // 失败不推进，下轮重试整窗（at-least-once，无幂等要求——真接口接入时再定去重语义）。
    public long LastPdSyncedId { get; set; }
    public long LastWmSyncedId { get; set; }
    public long LastWbaSyncedId { get; set; }
}
