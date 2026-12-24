using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Health;

namespace LightSourceMonitor.Tests.TestHelpers;

public sealed class FakeRuntimeHealthService : IRuntimeHealthService
{
    public FakeRuntimeHealthService() : this(RuntimeHealthSnapshot.Initial(DateTimeOffset.Now)) { }
    public FakeRuntimeHealthService(RuntimeHealthSnapshot snapshot) => CurrentSnapshot = snapshot;
    public RuntimeHealthSnapshot CurrentSnapshot { get; }
    public event Action<RuntimeHealthSnapshot>? SnapshotChanged { add { } remove { } }
    public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
