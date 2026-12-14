using System.Data;
using System.IO;
using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LightSourceMonitor.Tests.Data;

/// <summary>
/// LegacySchemaRepair：把带 LaserChannels 外键的旧库（仓库早期迁移链产物）无损修复为新 schema。
/// 使用临时文件库：修复过程会释放底层连接，内存库会随连接销毁，文件库才能验证跨连接的重建结果。
/// </summary>
public class LegacySchemaRepairTests : IDisposable
{
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"lsm-repair-{Guid.NewGuid():N}.db");
    private readonly SqliteTestDb _db;

    public LegacySchemaRepairTests()
    {
        _db = new SqliteTestDb(_dbFile);
    }

    private async Task CreateLegacySchemaAsync()
    {
        await using var ctx = _db.NewDbContext();
        // 模拟旧库：卸掉 EF 新 schema，换成带 LaserChannels 外键的旧表
        await ctx.Database.ExecuteSqlRawAsync(@"
DROP TABLE IF EXISTS ""AlarmEvents"";
DROP TABLE IF EXISTS ""MeasurementRecords"";
DROP TABLE IF EXISTS ""LaserChannels"";
CREATE TABLE ""LaserChannels"" (
    ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_LaserChannels"" PRIMARY KEY AUTOINCREMENT
);
CREATE TABLE ""AlarmEvents"" (
    ""Id""            INTEGER NOT NULL CONSTRAINT ""PK_AlarmEvents"" PRIMARY KEY AUTOINCREMENT,
    ""ChannelId""     INTEGER NOT NULL REFERENCES ""LaserChannels"" (""Id""),
    ""OccurredAt""    TEXT    NOT NULL,
    ""ResolvedAt""    TEXT    NULL,
    ""AlarmType""     INTEGER NOT NULL,
    ""Level""         INTEGER NOT NULL,
    ""MeasuredValue"" REAL    NOT NULL,
    ""SpecValue""     REAL    NOT NULL,
    ""Delta""         REAL    NOT NULL,
    ""EmailSent""     INTEGER NOT NULL
);
CREATE TABLE ""MeasurementRecords"" (
    ""Id""            INTEGER NOT NULL CONSTRAINT ""PK_MeasurementRecords"" PRIMARY KEY AUTOINCREMENT,
    ""ChannelId""     INTEGER NOT NULL REFERENCES ""LaserChannels"" (""Id""),
    ""Timestamp""     TEXT    NOT NULL,
    ""Power""         REAL    NOT NULL,
    ""Wavelength""    REAL    NOT NULL,
    ""IsSyncedToTms"" INTEGER NOT NULL
);
INSERT INTO ""LaserChannels"" (""Id"") VALUES (1);
INSERT INTO ""AlarmEvents"" (""ChannelId"",""OccurredAt"",""ResolvedAt"",""AlarmType"",""Level"",""MeasuredValue"",""SpecValue"",""Delta"",""EmailSent"")
VALUES (1, '2026-03-01 00:00:00', NULL, 0, 1, -9.5, -9.0, 0.5, 0);
INSERT INTO ""MeasurementRecords"" (""ChannelId"",""Timestamp"",""Power"",""Wavelength"",""IsSyncedToTms"")
VALUES (1, '2026-03-01 00:00:01', -9.5, 1550.0, 0);
");
    }

    /// <summary>修复过程会释放底层连接；文件库重新打开即可继续验证。</summary>
    private void EnsureConnectionOpen()
    {
        if (_db.Connection.State != ConnectionState.Open)
            _db.Connection.Open();
    }

    [Fact]
    public async Task RepairLegacySchema_RemovesFk_PreservesData_DropsLaserChannels()
    {
        await CreateLegacySchemaAsync();

        bool repaired;
        await using (var ctx = _db.NewDbContext())
        {
            repaired = await LegacySchemaRepair.EnsureNoLegacyLaserChannelForeignKeysAsync(ctx);
        }

        Assert.True(repaired);
        EnsureConnectionOpen();

        await using (var ctx = _db.NewDbContext())
        {
            var tables = await ctx.Database
                .SqlQueryRaw<string>("SELECT name AS [Value] FROM sqlite_master WHERE type = 'table' ORDER BY name")
                .ToListAsync();

            Assert.DoesNotContain("LaserChannels", tables);
            Assert.Contains("AlarmEvents", tables);
            Assert.Contains("MeasurementRecords", tables);

            // 数据保留
            Assert.Equal(1, await ctx.AlarmEvents.CountAsync());
            Assert.Equal(1, await ctx.MeasurementRecords.CountAsync());

            // 新 schema 可正常写入（外键已剥离，ChannelId 不再要求存在于 LaserChannels）
            ctx.MeasurementRecords.Add(new MeasurementRecord
            {
                ChannelId = 999, Timestamp = DateTime.Now, Power = -8, Wavelength = 1550
            });
            await ctx.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Repair_IsIdempotent_OnCleanSchema()
    {
        bool repaired;
        await using (var ctx = _db.NewDbContext())
        {
            repaired = await LegacySchemaRepair.EnsureNoLegacyLaserChannelForeignKeysAsync(ctx);
        }

        Assert.False(repaired);
        EnsureConnectionOpen();

        await using (var ctx = _db.NewDbContext())
        {
            // EnsureCreated 的新 schema 未被破坏
            Assert.Equal(0, await ctx.AlarmEvents.CountAsync());
            var tables = await ctx.Database
                .SqlQueryRaw<string>("SELECT name AS [Value] FROM sqlite_master WHERE type = 'table' ORDER BY name")
                .ToListAsync();
            Assert.Contains("AlarmEvents", tables);
            Assert.Contains("MeasurementRecords", tables);
            Assert.DoesNotContain("LaserChannels", tables);
        }
    }

    public void Dispose() => _db.Dispose();
}
