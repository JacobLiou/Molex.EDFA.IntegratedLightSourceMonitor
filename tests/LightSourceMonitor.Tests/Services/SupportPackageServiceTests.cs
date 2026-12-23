using System.IO;
using System.IO.Compression;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Support;
using LightSourceMonitor.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LightSourceMonitor.Tests.Services;

public class SupportPackageServiceTests
{
    [Fact]
    public async Task Export_ContainsDiagnosticsButNoSecretsOrDatabase()
    {
        using var temp = new TempRuntimeDirectory();
        Directory.CreateDirectory(temp.Paths.ConfigDirectory);
        Directory.CreateDirectory(temp.Paths.LogsDirectory);
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "appsettings.json"),
            "{\"Driver\":{\"Mode\":\"Simulated\"},\"Tms\":{\"ApiKey\":\"top-secret-key\"}}");
        await File.WriteAllTextAsync(Path.Combine(temp.Paths.ConfigDirectory, "EmailConfig.json"),
            "{\"apiUrl\":\"http://localhost/email\",\"recipients\":\"person@example.com\"}");
        await File.WriteAllTextAsync(Path.Combine(temp.Paths.ConfigDirectory, "TopologyConfig.json"),
            "{\"version\":2,\"nodes\":[]}");
        await File.WriteAllTextAsync(Path.Combine(temp.Paths.LogsDirectory, "log-20261223.txt"), "sample log");
        await File.WriteAllTextAsync(Path.Combine(temp.Paths.LogsDirectory, "diag-20261223.json"), "{\"result\":\"ok\"}");
        await File.WriteAllTextAsync(temp.Paths.DatabasePath, "FULL-DATABASE-SECRET");

        var buildInfo = new BuildInfoService(temp.Paths, Options.Create(new TopologySettings { Version = 2 }));
        var service = new SupportPackageService(temp.Paths, new StubHealthService(), new StubBackupService(),
            buildInfo, new TestTimeProvider(), NullLogger<SupportPackageService>.Instance);

        var result = await service.ExportAsync();

        Assert.True(File.Exists(result.PackagePath));
        using var archive = ZipFile.OpenRead(result.PackagePath);
        var names = archive.Entries.Select(entry => entry.FullName).ToList();
        Assert.Contains("manifest.json", names);
        Assert.Contains("version.json", names);
        Assert.Contains("health-snapshot.json", names);
        Assert.Contains("backup-status.json", names);
        Assert.Contains("metrics.json", names);
        Assert.Contains("config-sanitized/appsettings.json", names);
        Assert.Contains("config-sanitized/config/EmailConfig.json", names);
        Assert.Contains("logs/log-20261223.txt", names);
        Assert.Contains("diagnostics/diag-20261223.json", names);
        Assert.DoesNotContain(names, name => name.EndsWith("monitor.db", StringComparison.OrdinalIgnoreCase));

        var allText = string.Join('\n', archive.Entries.Select(ReadEntry));
        Assert.DoesNotContain("top-secret-key", allText);
        Assert.DoesNotContain("person@example.com", allText);
        Assert.DoesNotContain("FULL-DATABASE-SECRET", allText);
        Assert.Contains("***", allText);
        Assert.Contains("1.1.0", allText);
    }

    [Fact]
    public void ConfigurationRedactor_RedactsNestedSecretsButKeepsOperationalValues()
    {
        const string json = "{\"apiKey\":\"key-value\",\"nested\":{\"password\":\"password-value\",\"safe\":42},\"items\":[{\"accessToken\":\"token-value\"}]}";

        var sanitized = ConfigurationRedactor.RedactJson(json);

        Assert.DoesNotContain("key-value", sanitized);
        Assert.DoesNotContain("password-value", sanitized);
        Assert.DoesNotContain("token-value", sanitized);
        Assert.Contains("safe", sanitized);
        Assert.Contains("42", sanitized);
    }

    [Fact]
    public void ConfigurationRedactor_FingerprintModeOmitsVolatileRuntimeState()
    {
        const string json = "{\"isEnabled\":true,\"lastPdSyncedId\":500,\"lastDailyHealthReportDate\":\"2026-12-23\",\"lastDailyHealthSuccessAt\":\"2026-12-23T08:00:00+08:00\"}";

        var sanitized = ConfigurationRedactor.RedactJson(json, excludeRuntimeState: true);

        Assert.Contains("isEnabled", sanitized);
        Assert.DoesNotContain("lastPdSyncedId", sanitized);
        Assert.DoesNotContain("lastDailyHealthReportDate", sanitized);
        Assert.DoesNotContain("lastDailyHealthSuccessAt", sanitized);
    }

    private static string ReadEntry(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private sealed class StubHealthService : IRuntimeHealthService
    {
        public RuntimeHealthSnapshot CurrentSnapshot { get; } = RuntimeHealthSnapshot.Initial(
            new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        public event Action<RuntimeHealthSnapshot>? SnapshotChanged { add { } remove { } }
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubBackupService : IDatabaseBackupService
    {
        public DatabaseBackupSnapshot Status { get; } = new()
        {
            State = DatabaseBackupState.Success,
            LastSuccessAt = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero),
            LastBackupFileName = "monitor-test.db",
            RetainedFileCount = 1
        };
        public Task<DatabaseBackupSnapshot> BackupNowAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);
    }
}
