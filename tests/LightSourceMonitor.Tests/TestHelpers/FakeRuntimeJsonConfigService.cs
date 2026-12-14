using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Config;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>内存版运行时配置服务：三类配置可独立设置，未设置时返回给定默认值。</summary>
public sealed class FakeRuntimeJsonConfigService : IRuntimeJsonConfigService
{
    public AcquisitionConfig? Acquisition { get; set; }
    public EmailConfig? Email { get; set; }
    public TmsConfig? Tms { get; set; }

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
}
