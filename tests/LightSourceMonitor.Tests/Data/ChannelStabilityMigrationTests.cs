using System.IO;
using LightSourceMonitor.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LightSourceMonitor.Tests.Data;

public class ChannelStabilityMigrationTests
{
    [Fact]
    public async Task Migrate_CreatesStabilityTableAndCompositeIndex()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stability-migration-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<MonitorDbContext>().UseSqlite($"Data Source={path}").Options;
        try
        {
            await using var db = new MonitorDbContext(options);
            Assert.Contains("20261223160000_AddChannelStabilityRecords", db.Database.GetMigrations());
            Assert.Contains("20261223170000_AddIncidentWorkflow", db.Database.GetMigrations());
            await db.Database.MigrateAsync();

            Assert.Equal(0, await db.ChannelStabilityRecords.CountAsync());
            var index = db.Database.SqlQueryRaw<string>(
                "SELECT name AS Value FROM sqlite_master WHERE type='index' AND name='IX_ChannelStabilityRecords_ChannelId_MetricKind_Timestamp'").Single();
            Assert.Equal("IX_ChannelStabilityRecords_ChannelId_MetricKind_Timestamp", index);
            Assert.Equal(0, await db.AlarmNotificationRecords.CountAsync());
            var alarmColumns = db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('AlarmEvents')").ToList();
            Assert.Contains("AcknowledgedAt", alarmColumns);
            Assert.Contains("AcknowledgedBy", alarmColumns);
            Assert.Contains("AckNote", alarmColumns);
            Assert.Contains("EscalatedAt", alarmColumns);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
