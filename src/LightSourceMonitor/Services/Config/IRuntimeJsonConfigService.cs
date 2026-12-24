using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Config;

/// <summary>
/// 运行时通用配置（<c>config/*.json</c>），与 SQLite 中的趋势/告警数据分离。
/// </summary>
public interface IRuntimeJsonConfigService
{
    Task<AcquisitionConfig> LoadAcquisitionAsync(CancellationToken cancellationToken = default);
    Task SaveAcquisitionAsync(AcquisitionConfig config, CancellationToken cancellationToken = default);

    Task<EmailConfig> LoadEmailAsync(CancellationToken cancellationToken = default);
    Task SaveEmailAsync(EmailConfig config, CancellationToken cancellationToken = default);

    Task<TmsConfig> LoadTmsAsync(CancellationToken cancellationToken = default);
    Task SaveTmsAsync(TmsConfig config, CancellationToken cancellationToken = default);

    Task<MaintenanceConfig> LoadMaintenanceAsync(CancellationToken cancellationToken = default);
    Task SaveMaintenanceAsync(MaintenanceConfig config, CancellationToken cancellationToken = default);

    /// <summary>机房拓扑配置（v1 读取自动迁移 v2；损坏/缺失时返回空配置，由页面引导）。</summary>
    Task<TopologySettings> LoadTopologyAsync(CancellationToken cancellationToken = default);

    /// <summary>保存机房拓扑配置（v2，原子写盘）。保存失败抛出异常由调用方呈现。</summary>
    Task SaveTopologyAsync(TopologySettings config, CancellationToken cancellationToken = default);
}
