using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;

namespace LightSourceMonitor.Tests.TestHelpers;

public sealed class FakeMaintenanceService : IMaintenanceService
{
    public MaintenanceStatus Status { get; private set; } = new();

    public Task<MaintenanceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status);

    public Task<MaintenanceStatus> StartAsync(TimeSpan duration, string reason, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.Now;
        Status = new MaintenanceStatus
        {
            IsSuppressed = true,
            StartAt = now,
            EndAt = now + duration,
            Reason = reason,
            Remaining = duration
        };
        return Task.FromResult(Status);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Status = Status with { IsSuppressed = false, Remaining = TimeSpan.Zero };
        return Task.CompletedTask;
    }

    public Task<bool> IsSuppressedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status.IsSuppressed);
}
