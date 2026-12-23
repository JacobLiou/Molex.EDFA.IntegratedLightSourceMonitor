using System.IO;
using LightSourceMonitor.Services.Runtime;

namespace LightSourceMonitor.Tests.TestHelpers;

public sealed class TempRuntimeDirectory : IDisposable
{
    public TempRuntimeDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "LightSourceMonitorTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new RuntimePaths(Root);
    }

    public string Root { get; }
    public RuntimePaths Paths { get; }

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
    }
}
