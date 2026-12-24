using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Config;

namespace LightSourceMonitor.Services.Alarm;

public interface IMaintenanceService
{
    Task<MaintenanceStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<MaintenanceStatus> StartAsync(TimeSpan duration, string reason, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task<bool> IsSuppressedAsync(CancellationToken cancellationToken = default);
}

public sealed class MaintenanceService : IMaintenanceService
{
    private readonly IRuntimeJsonConfigService _configService;
    private readonly TimeProvider _timeProvider;

    public MaintenanceService(IRuntimeJsonConfigService configService, TimeProvider timeProvider)
    {
        _configService = configService;
        _timeProvider = timeProvider;
    }

    public async Task<MaintenanceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var config = await _configService.LoadMaintenanceAsync(cancellationToken);
        var now = _timeProvider.GetLocalNow();
        var active = config.Enabled && now >= config.StartAt && now < config.EndAt;
        return new MaintenanceStatus
        {
            IsSuppressed = active,
            StartAt = config.StartAt,
            EndAt = config.EndAt,
            Reason = config.Reason,
            Remaining = active ? config.EndAt - now : TimeSpan.Zero
        };
    }

    public async Task<MaintenanceStatus> StartAsync(TimeSpan duration, string reason, CancellationToken cancellationToken = default)
    {
        var config = await _configService.LoadMaintenanceAsync(cancellationToken);
        var now = _timeProvider.GetLocalNow();
        config.Enabled = true;
        config.StartAt = now;
        config.EndAt = now + TimeSpan.FromMinutes(Math.Clamp(duration.TotalMinutes, 1, 1440));
        config.Reason = string.IsNullOrWhiteSpace(reason) ? "Planned maintenance" : reason.Trim();
        await _configService.SaveMaintenanceAsync(config, cancellationToken);
        return await GetStatusAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var config = await _configService.LoadMaintenanceAsync(cancellationToken);
        config.Enabled = false;
        await _configService.SaveMaintenanceAsync(config, cancellationToken);
    }

    public async Task<bool> IsSuppressedAsync(CancellationToken cancellationToken = default) =>
        (await GetStatusAsync(cancellationToken)).IsSuppressed;
}
