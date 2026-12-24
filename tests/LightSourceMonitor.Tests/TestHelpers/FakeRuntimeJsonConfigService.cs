using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Config;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>内存版运行时配置服务：各类配置可独立设置，未设置时返回给定默认值。</summary>
public sealed class FakeRuntimeJsonConfigService : IRuntimeJsonConfigService
{
    public AcquisitionConfig? Acquisition { get; set; }
    public EmailConfig? Email { get; set; }
    public TmsConfig? Tms { get; set; }
    public MaintenanceConfig? Maintenance { get; set; }
    public TopologySettings? Topology { get; set; }
    public TopologySettings? LastSavedTopology { get; private set; }

    public Task<AcquisitionConfig> LoadAcquisitionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Acquisition ?? new AcquisitionConfig());

    public Task SaveAcquisitionAsync(AcquisitionConfig config, CancellationToken cancellationToken = default)
    {
        Acquisition = config;
        return Task.CompletedTask;
    }

    public Task<EmailConfig> LoadEmailAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Email ?? new EmailConfig());

    public Task SaveEmailAsync(EmailConfig config, CancellationToken cancellationToken = default)
    {
        Email = config;
        return Task.CompletedTask;
    }

    public Task<TmsConfig> LoadTmsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Tms ?? new TmsConfig());

    public Task SaveTmsAsync(TmsConfig config, CancellationToken cancellationToken = default)
    {
        Tms = config;
        return Task.CompletedTask;
    }

    public Task<MaintenanceConfig> LoadMaintenanceAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Maintenance ?? new MaintenanceConfig());

    public Task SaveMaintenanceAsync(MaintenanceConfig config, CancellationToken cancellationToken = default)
    {
        Maintenance = config;
        return Task.CompletedTask;
    }

    public Task<TopologySettings> LoadTopologyAsync(CancellationToken cancellationToken = default)
    {
        var settings = Topology ?? new TopologySettings();
        settings.NormalizeToV2();
        return Task.FromResult(settings);
    }

    public Task SaveTopologyAsync(TopologySettings config, CancellationToken cancellationToken = default)
    {
        LastSavedTopology = config;
        Topology = config;
        return Task.CompletedTask;
    }
}
