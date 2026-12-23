using System.IO;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Services.Backup;

public sealed class DatabaseBackupService : BackgroundService, IDatabaseBackupService
{
    private const string BackupFilePrefix = "monitor-";
    private readonly IRuntimePaths _paths;
    private readonly ILogger<DatabaseBackupService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly int _retentionCount;
    private readonly SemaphoreSlim _backupGate = new(1, 1);
    private readonly object _statusLock = new();
    private DatabaseBackupSnapshot _status = new();
    private DateTimeOffset _nextDailyAttempt = DateTimeOffset.MinValue;

    public DatabaseBackupSnapshot Status
    {
        get { lock (_statusLock) return _status; }
    }

    public DatabaseBackupService(
        IRuntimePaths paths,
        ILogger<DatabaseBackupService> logger,
        TimeProvider timeProvider,
        int retentionCount = 7)
    {
        _paths = paths;
        _logger = logger;
        _timeProvider = timeProvider;
        _retentionCount = Math.Max(1, retentionCount);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        InitializeFromExistingBackups();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = _timeProvider.GetLocalNow();
                if (ShouldRunDailyBackup(now))
                    await BackupNowAsync(stoppingToken);
                await Task.Delay(TimeSpan.FromMinutes(1), _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Scheduled SQLite backup failed");
                try { await Task.Delay(TimeSpan.FromMinutes(1), _timeProvider, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private bool ShouldRunDailyBackup(DateTimeOffset now)
    {
        if (now.Hour < 2 || now < _nextDailyAttempt)
            return false;
        var status = Status;
        return status.LastSuccessAt?.LocalDateTime.Date != now.LocalDateTime.Date;
    }

    private void InitializeFromExistingBackups()
    {
        try
        {
            if (!Directory.Exists(_paths.BackupDirectory)) return;
            var files = Directory.GetFiles(_paths.BackupDirectory, $"{BackupFilePrefix}*.db")
                .Select(path => new FileInfo(path)).OrderByDescending(file => file.Name).ToList();
            if (files.Count == 0) return;
            var latest = files[0];
            SetStatus(new DatabaseBackupSnapshot
            {
                State = DatabaseBackupState.Success,
                LastSuccessAt = new DateTimeOffset(latest.LastWriteTime, _timeProvider.LocalTimeZone.GetUtcOffset(latest.LastWriteTime)),
                LastBackupFileName = latest.Name,
                LastBackupSizeBytes = latest.Length,
                RetainedFileCount = files.Count
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize SQLite backup status");
        }
    }

    public async Task<DatabaseBackupSnapshot> BackupNowAsync(CancellationToken cancellationToken = default)
    {
        await _backupGate.WaitAsync(cancellationToken);
        try
        {
            var previous = Status;
            var attempt = _timeProvider.GetLocalNow();
            SetStatus(previous with
            {
                State = DatabaseBackupState.Running,
                LastAttemptAt = attempt,
                LastError = null
            });
            try
            {
                var result = await Task.Run(() => CreateVerifiedBackup(attempt), cancellationToken);
                var retained = ApplyRetention();
                SetStatus(previous with
                {
                    State = DatabaseBackupState.Success,
                    LastAttemptAt = attempt,
                    LastSuccessAt = _timeProvider.GetLocalNow(),
                    LastError = null,
                    LastBackupFileName = Path.GetFileName(result.FullName),
                    LastBackupSizeBytes = result.Length,
                    RetainedFileCount = retained,
                    ConsecutiveFailures = 0
                });
                _nextDailyAttempt = _timeProvider.GetLocalNow().AddHours(1);
                _logger.LogInformation("SQLite online backup verified: {Path} ({Size} bytes, retained {Retained})",
                    result.FullName, result.Length, retained);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                SetStatus(previous);
                throw;
            }
            catch (Exception ex)
            {
                SetStatus(previous with
                {
                    State = DatabaseBackupState.Failed,
                    LastAttemptAt = attempt,
                    LastError = ex.Message,
                    RetainedFileCount = CountExistingBackups(),
                    ConsecutiveFailures = previous.ConsecutiveFailures + 1
                });
                _nextDailyAttempt = _timeProvider.GetLocalNow().AddHours(1);
                _logger.LogWarning(ex, "SQLite online backup failed");
            }
            return Status;
        }
        finally
        {
            _backupGate.Release();
        }
    }

    private FileInfo CreateVerifiedBackup(DateTimeOffset attempt)
    {
        if (!File.Exists(_paths.DatabasePath))
            throw new FileNotFoundException("SQLite database does not exist yet", _paths.DatabasePath);

        Directory.CreateDirectory(_paths.BackupDirectory);
        var stamp = attempt.ToString("yyyyMMdd-HHmmss-fff");
        var finalPath = Path.Combine(_paths.BackupDirectory, $"{BackupFilePrefix}{stamp}.db");
        var temporaryPath = finalPath + ".tmp";
        try
        {
            var sourceConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = _paths.DatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ConnectionString;
            var destinationConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ConnectionString;

            using (var source = new SqliteConnection(sourceConnectionString))
            using (var destination = new SqliteConnection(destinationConnectionString))
            {
                source.Open();
                destination.Open();
                source.BackupDatabase(destination);
            }

            using (var verification = new SqliteConnection(destinationConnectionString))
            {
                verification.Open();
                using var command = verification.CreateCommand();
                command.CommandText = "PRAGMA integrity_check;";
                var result = command.ExecuteScalar()?.ToString();
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"SQLite backup integrity_check failed: {result}");
            }

            File.Move(temporaryPath, finalPath);
            return new FileInfo(finalPath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private int ApplyRetention()
    {
        var files = Directory.GetFiles(_paths.BackupDirectory, $"{BackupFilePrefix}*.db")
            .Select(path => new FileInfo(path)).OrderByDescending(file => file.Name).ToList();
        foreach (var old in files.Skip(_retentionCount))
        {
            try { old.Delete(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to remove old SQLite backup {Path}", old.FullName); }
        }
        return CountExistingBackups();
    }

    private int CountExistingBackups() => Directory.Exists(_paths.BackupDirectory)
        ? Directory.GetFiles(_paths.BackupDirectory, $"{BackupFilePrefix}*.db").Length
        : 0;

    private void SetStatus(DatabaseBackupSnapshot status)
    {
        lock (_statusLock) _status = status;
    }

    public override void Dispose()
    {
        _backupGate.Dispose();
        base.Dispose();
    }
}
