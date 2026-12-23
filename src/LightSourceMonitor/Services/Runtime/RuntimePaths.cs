using System.IO;

namespace LightSourceMonitor.Services.Runtime;

public interface IRuntimePaths
{
    string BaseDirectory { get; }
    string ConfigDirectory { get; }
    string LogsDirectory { get; }
    string BackupDirectory { get; }
    string SupportPackageDirectory { get; }
    string DatabasePath { get; }
}

public sealed class RuntimePaths : IRuntimePaths
{
    public RuntimePaths() : this(AppContext.BaseDirectory) { }

    public RuntimePaths(string baseDirectory)
    {
        BaseDirectory = Path.GetFullPath(baseDirectory);
        ConfigDirectory = Path.Combine(BaseDirectory, "config");
        LogsDirectory = Path.Combine(BaseDirectory, "logs");
        BackupDirectory = Path.Combine(BaseDirectory, "backups");
        SupportPackageDirectory = Path.Combine(BaseDirectory, "support-packages");
        DatabasePath = Path.Combine(BaseDirectory, "monitor.db");
    }

    public string BaseDirectory { get; }
    public string ConfigDirectory { get; }
    public string LogsDirectory { get; }
    public string BackupDirectory { get; }
    public string SupportPackageDirectory { get; }
    public string DatabasePath { get; }
}
