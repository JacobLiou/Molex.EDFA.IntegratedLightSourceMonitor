using System.IO;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class DatabaseBackupServiceTests
{
    [Fact]
    public async Task Backup_PassesIntegrityCheckAndCanBeRestored()
    {
        using var temp = new TempRuntimeDirectory();
        CreateSourceDatabase(temp.Paths.DatabasePath, rowCount: 42);
        using var service = CreateService(temp);

        var result = await service.BackupNowAsync();

        Assert.Equal(DatabaseBackupState.Success, result.State);
        Assert.Equal(1, result.RetainedFileCount);
        var backupPath = Path.Combine(temp.Paths.BackupDirectory, result.LastBackupFileName);
        Assert.True(File.Exists(backupPath));
        Assert.Equal(42, ReadRowCount(backupPath));

        var restoredPath = Path.Combine(temp.Root, "restored.db");
        File.Copy(backupPath, restoredPath);
        Assert.Equal(42, ReadRowCount(restoredPath));
    }

    [Fact]
    public async Task Backup_RollingRetentionKeepsOnlyNewestFiles()
    {
        using var temp = new TempRuntimeDirectory();
        CreateSourceDatabase(temp.Paths.DatabasePath, rowCount: 1);
        var time = new TestTimeProvider();
        using var service = new DatabaseBackupService(temp.Paths,
            NullLogger<DatabaseBackupService>.Instance, time, retentionCount: 2);

        await service.BackupNowAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        await service.BackupNowAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        var result = await service.BackupNowAsync();

        Assert.Equal(2, result.RetainedFileCount);
        Assert.Equal(2, Directory.GetFiles(temp.Paths.BackupDirectory, "monitor-*.db").Length);
        Assert.Empty(Directory.GetFiles(temp.Paths.BackupDirectory, "*.tmp"));
    }

    [Fact]
    public async Task BackupFailure_PreservesLastKnownGoodBackup()
    {
        using var temp = new TempRuntimeDirectory();
        CreateSourceDatabase(temp.Paths.DatabasePath, rowCount: 7);
        using var service = CreateService(temp);
        var first = await service.BackupNowAsync();
        var goodPath = Path.Combine(temp.Paths.BackupDirectory, first.LastBackupFileName);
        var firstSuccess = first.LastSuccessAt;
        File.Delete(temp.Paths.DatabasePath);

        var failed = await service.BackupNowAsync();

        Assert.Equal(DatabaseBackupState.Failed, failed.State);
        Assert.Equal(firstSuccess, failed.LastSuccessAt);
        Assert.Equal(1, failed.ConsecutiveFailures);
        Assert.True(File.Exists(goodPath));
        Assert.Equal(7, ReadRowCount(goodPath));
    }

    private static DatabaseBackupService CreateService(TempRuntimeDirectory temp) => new(
        temp.Paths, NullLogger<DatabaseBackupService>.Instance, new TestTimeProvider(), retentionCount: 7);

    private static void CreateSourceDatabase(string path, int rowCount)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ConnectionString);
        connection.Open();
        Execute(connection, "CREATE TABLE sample (id INTEGER PRIMARY KEY, value TEXT);");
        for (var i = 0; i < rowCount; i++)
            Execute(connection, $"INSERT INTO sample(value) VALUES ('value-{i}');");
    }

    private static int ReadRowCount(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sample;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
