using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Runtime;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Support;

public sealed class BuildInfoService : IBuildInfoService
{
    public BuildInfoSnapshot Current { get; }

    public BuildInfoService(IRuntimePaths paths, IOptions<TopologySettings> topologyOptions)
    {
        var assembly = typeof(BuildInfoService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.1.0+local";
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToList();
        var commit = metadata.FirstOrDefault(item => item.Key == "GitCommit")?.Value;
        if (string.IsNullOrWhiteSpace(commit))
            commit = metadata.FirstOrDefault(item => item.Key == "SourceRevisionId")?.Value;
        if (string.IsNullOrWhiteSpace(commit))
        {
            var suffix = informational.Contains('+') ? informational.Split('+')[^1] : "";
            var match = System.Text.RegularExpressions.Regex.Match(suffix, "[0-9a-fA-F]{7,40}$");
            commit = match.Success ? match.Value : "local";
        }
        if (System.Text.RegularExpressions.Regex.IsMatch(commit, "^[0-9a-fA-F]{12,40}$"))
            commit = commit[..12];
        var version = assembly.GetName().Version?.ToString(3) ?? "1.1.0";
        var buildTimeText = metadata.FirstOrDefault(item => item.Key == "BuildTimeUtc")?.Value;
        var buildTime = DateTimeOffset.TryParse(buildTimeText, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : File.Exists(assembly.Location) ? new DateTimeOffset(File.GetLastWriteTimeUtc(assembly.Location), TimeSpan.Zero) : DateTimeOffset.MinValue;

        Current = new BuildInfoSnapshot
        {
            Version = version,
            InformationalVersion = $"{version}+{commit}",
            Commit = commit,
            BuildTimeUtc = buildTime,
            Platform = "win-x86",
            TopologyConfigVersion = topologyOptions.Value.Version,
            ConfigFingerprint = ComputeConfigFingerprint(paths)
        };
    }

    private static string ComputeConfigFingerprint(IRuntimePaths paths)
    {
        var files = Directory.Exists(paths.BaseDirectory)
            ? Directory.GetFiles(paths.BaseDirectory, "appsettings*.json").ToList()
            : [];
        if (Directory.Exists(paths.ConfigDirectory))
            files.AddRange(Directory.GetFiles(paths.ConfigDirectory, "*.json"));

        using var sha = SHA256.Create();
        foreach (var path in files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var relative = Path.GetRelativePath(paths.BaseDirectory, path);
                var sanitized = ConfigurationRedactor.RedactJson(File.ReadAllText(path), excludeRuntimeState: true);
                var bytes = Encoding.UTF8.GetBytes(relative + "\n" + sanitized + "\n");
                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            }
            catch
            {
                // 配置文件损坏由启动校验/诊断报告负责；指纹跳过不可解析文件。
            }
        }
        sha.TransformFinalBlock([], 0, 0);
        return files.Count == 0 ? "" : Convert.ToHexString(sha.Hash ?? [])[..12].ToLowerInvariant();
    }
}
