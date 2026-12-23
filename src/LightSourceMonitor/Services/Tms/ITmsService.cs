using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Tms;

/// <summary>
/// TMS 上报服务（简单版契约，自设计——真接口就绪后在 payload adapter 处对齐）：
/// 三流分型端点（PD / WM / WBA）+ Id 游标 + Simulated/Rest 双模式。
/// </summary>
public interface ITmsService
{
    /// <summary>
    /// 执行一轮上传：按游标取三表新数据 → Simulated 模式直接标记成功 / Rest 模式 POST 上传
    /// → 成功推进并持久化游标；失败不推进（下轮重试整窗，at-least-once）。
    /// </summary>
    Task RunUploadCycleAsync(CancellationToken cancellationToken = default);

    /// <summary>连通性测试：Simulated 模式恒真；Rest 模式 GET {BaseUrl}/health。</summary>
    Task<bool> TestConnectionAsync();

    /// <summary>最近一轮同步状态摘要（设置页展示）。</summary>
    string SyncStatusSummary { get; }

    /// <summary>结构化最近执行结果（运行健康页；失败与无新数据严格区分）。</summary>
    TmsSyncSnapshot SyncStatus { get; }
}
