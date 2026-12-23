using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Health;

public interface IRuntimeHealthService
{
    RuntimeHealthSnapshot CurrentSnapshot { get; }
    event Action<RuntimeHealthSnapshot>? SnapshotChanged;
    Task RefreshAsync(CancellationToken cancellationToken = default);
}
