using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Runtime;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Services.Support;

public sealed class SupportPackageService : ISupportPackageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IRuntimePaths _paths;
    private readonly IRuntimeHealthService _healthService;
    private readonly IDatabaseBackupService _backupService;
    private readonly IBuildInfoService _buildInfoService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SupportPackageService> _logger;

    public SupportPackageService(
        IRuntimePaths paths,
        IRuntimeHealthService healthService,
        IDatabaseBackupService backupService,
        IBuildInfoService buildInfoService,
        TimeProvider timeProvider,
        ILogger<SupportPackageService> logger)
    {
        _paths = paths;
        _healthService = healthService;
        _backupService = backupService;
        _buildInfoService = buildInfoService;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task<SupportPackageResult> ExportAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => CreatePackage(cancellationToken), cancellationToken);

    private SupportPackageResult CreatePackage(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.SupportPackageDirectory);
        var now = _timeProvider.GetLocalNow();
        var finalPath = Path.Combine(_paths.SupportPackageDirectory, $"support-{now:yyyyMMdd-HHmmss}.zip");
        var temporaryPath = finalPath + ".tmp";
        var warnings = new List<string>();
        var entryCount = 0;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                AddJson(archive, "version.json", _buildInfoService.Current, ref entryCount);
                AddJson(archive, "health-snapshot.json", _healthService.CurrentSnapshot, ref entryCount);
                AddJson(archive, "backup-status.json", _backupService.Status, ref entryCount);
                AddJson(archive, "metrics.json", CollectProcessMetrics(), ref entryCount);
                AddSanitizedConfigs(archive, warnings, ref entryCount);
                AddRecentFiles(archive, warnings, ref entryCount);
                AddJson(archive, "manifest.json", new
                {
                    Product = _buildInfoService.Current.ProductName,
                    GeneratedAt = now,
                    Build = _buildInfoService.Current,
                    Os = RuntimeInformation.OSDescription,
                    OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
                    ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    ContainsDatabase = false,
                    ConfigurationFilesSanitized = true,
                    Warnings = warnings
                }, ref entryCount);
            }

            File.Move(temporaryPath, finalPath);
            var result = new SupportPackageResult
            {
                PackagePath = finalPath,
                SizeBytes = new FileInfo(finalPath).Length,
                EntryCount = entryCount,
                Warnings = warnings
            };
            _logger.LogInformation("Support package exported: {Path} ({Entries} entries, {Size} bytes)",
                finalPath, entryCount, result.SizeBytes);
            return result;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static object CollectProcessMetrics()
    {
        using var process = Process.GetCurrentProcess();
        return new
        {
            process.Id,
            process.WorkingSet64,
            process.PrivateMemorySize64,
            process.HandleCount,
            ThreadCount = process.Threads.Count,
            process.TotalProcessorTime,
            process.StartTime
        };
    }

    private void AddSanitizedConfigs(ZipArchive archive, List<string> warnings, ref int entryCount)
    {
        var files = Directory.Exists(_paths.BaseDirectory)
            ? Directory.GetFiles(_paths.BaseDirectory, "appsettings*.json").ToList()
            : [];
        if (Directory.Exists(_paths.ConfigDirectory))
            files.AddRange(Directory.GetFiles(_paths.ConfigDirectory, "*.json"));

        foreach (var path in files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var sanitized = ConfigurationRedactor.RedactJson(File.ReadAllText(path));
                var relative = Path.GetRelativePath(_paths.BaseDirectory, path).Replace('\\', '/');
                AddText(archive, $"config-sanitized/{relative}", sanitized, ref entryCount);
            }
            catch (Exception ex)
            {
                warnings.Add($"Skipped unreadable config {Path.GetFileName(path)}: {ex.Message}");
            }
        }
    }

    private void AddRecentFiles(ZipArchive archive, List<string> warnings, ref int entryCount)
    {
        if (!Directory.Exists(_paths.LogsDirectory)) return;
        foreach (var pattern in new[] { "log-*.txt", "watchdog-*.txt", "diag-*.json", "scan-*.json" })
        {
            var category = pattern.StartsWith("diag-", StringComparison.Ordinal) ? "diagnostics"
                : pattern.StartsWith("scan-", StringComparison.Ordinal) ? "diagnostics"
                : "logs";
            foreach (var path in Directory.GetFiles(_paths.LogsDirectory, pattern)
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(2))
            {
                if (path.Length > 5 * 1024 * 1024)
                {
                    warnings.Add($"Skipped oversized log {path.Name}");
                    continue;
                }
                AddFile(archive, path.FullName, $"{category}/{path.Name}", ref entryCount);
            }
        }
    }

    private static void AddJson<T>(ZipArchive archive, string entryName, T value, ref int entryCount) =>
        AddText(archive, entryName, JsonSerializer.Serialize(value, JsonOptions), ref entryCount);

    private static void AddText(ZipArchive archive, string entryName, string content, ref int entryCount)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
        entryCount++;
    }

    private static void AddFile(ZipArchive archive, string path, string entryName, ref int entryCount)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var output = entry.Open();
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        input.CopyTo(output);
        entryCount++;
    }
}
