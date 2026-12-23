using LightSourceMonitor.Models;

namespace LightSourceMonitor.Services.Backup;

public interface IDatabaseBackupService
{
    DatabaseBackupSnapshot Status { get; }
    Task<DatabaseBackupSnapshot> BackupNowAsync(CancellationToken cancellationToken = default);
}
