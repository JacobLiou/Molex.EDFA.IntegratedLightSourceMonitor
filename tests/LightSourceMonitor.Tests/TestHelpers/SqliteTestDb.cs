using System.IO;
using LightSourceMonitor.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LightSourceMonitor.Tests.TestHelpers;

/// <summary>
/// SQLite 测试库：默认内存库（连接保持打开以维持 :memory: 生命周期），
/// 也可用临时文件库（dataSource 传入文件路径，用于会释放底层连接的场景如 LegacySchemaRepair）。
/// 提供注册了 scoped <see cref="MonitorDbContext"/> 的 ServiceProvider，
/// 供 AlarmService / TrendService 等基于 CreateScope 的服务使用。
/// </summary>
public sealed class SqliteTestDb : IDisposable
{
    private readonly string? _filePath;
    public SqliteConnection Connection { get; }
    public IServiceProvider Services { get; }

    public SqliteTestDb(string? filePath = null)
    {
        _filePath = filePath;
        var connectionString = filePath != null
            ? new SqliteConnectionStringBuilder { DataSource = filePath }.ConnectionString
            : "Data Source=:memory:";

        Connection = new SqliteConnection(connectionString);
        Connection.Open();

        var services = new ServiceCollection();
        services.AddDbContext<MonitorDbContext>(_ => _.UseSqlite(Connection));
        Services = services.BuildServiceProvider();

        using var init = new MonitorDbContext(
            new DbContextOptionsBuilder<MonitorDbContext>().UseSqlite(Connection).Options);
        init.Database.EnsureCreated();
    }

    /// <summary>新建一个独立作用域的 DbContext（不与其他作用域共享 change tracker）。</summary>
    public MonitorDbContext NewDbContext()
    {
        var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
    }

    public void Dispose()
    {
        Connection.Dispose();
        if (_filePath != null)
        {
            try { if (File.Exists(_filePath)) File.Delete(_filePath); } catch { /* 忽略清理失败 */ }
        }
    }
}
