using System.IO;
using System.Text;
using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Runtime;
using LightSourceMonitor.Services.Stability;
using LightSourceMonitor.Services.Topology;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Inspection;

public sealed class MorningInspectionService : IMorningInspectionService
{
    private readonly IRuntimeHealthService _healthService;
    private readonly IChannelStabilityService _stabilityService;
    private readonly IChannelCatalog _channelCatalog;
    private readonly IDatabaseBackupService _backupService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TopologySettings _topologySettings;
    private readonly IRuntimePaths _paths;
    private readonly TimeProvider _timeProvider;
    private readonly MorningInspectionOptions _options;
    private readonly ILocalizationService _localization;

    public MorningInspectionService(
        IRuntimeHealthService healthService,
        IChannelStabilityService stabilityService,
        IChannelCatalog channelCatalog,
        IDatabaseBackupService backupService,
        IServiceScopeFactory scopeFactory,
        IOptions<TopologySettings> topologyOptions,
        IRuntimePaths paths,
        TimeProvider timeProvider,
        IOptions<MorningInspectionOptions> options,
        ILocalizationService localization)
    {
        _healthService = healthService;
        _stabilityService = stabilityService;
        _channelCatalog = channelCatalog;
        _backupService = backupService;
        _scopeFactory = scopeFactory;
        _topologySettings = topologyOptions.Value;
        _paths = paths;
        _timeProvider = timeProvider;
        _options = options.Value;
        _localization = localization;
    }

    public async Task<MorningInspectionReport> GenerateAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetLocalNow();
        var health = _healthService.CurrentSnapshot;
        var stability = _stabilityService.GetCurrentSnapshots();
        var items = new List<MorningInspectionItem>();
        items.AddRange(BuildStabilityItems(stability));
        items.AddRange(await BuildSpecItemsAsync(cancellationToken));
        items.AddRange(BuildSourceItems(health));
        items.AddRange(BuildExternalItems(health, now));

        return new MorningInspectionReport
        {
            GeneratedAt = now,
            ChannelCount = stability.Count,
            SourceCount = health.Sources.Count,
            Items = items.OrderByDescending(item => item.Severity)
                .ThenByDescending(item => item.Score)
                .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Clamp(_options.TopN, 1, 50))
                .ToList()
        };
    }

    private IEnumerable<MorningInspectionItem> BuildStabilityItems(IReadOnlyList<ChannelStabilitySnapshot> snapshots)
    {
        foreach (var snapshot in snapshots.Where(snapshot => snapshot.Status == ChannelStabilityStatus.Degraded && snapshot.BaselineRatio.HasValue))
        {
            var impact = TopologyImpactAnalyzer.Analyze(_topologySettings, snapshot.DeviceSN, ChannelIndex(snapshot));
            yield return new MorningInspectionItem
            {
                Id = $"stability:{snapshot.MetricKind}:{snapshot.ChannelId}",
                Category = MorningInspectionCategory.StabilityDeviation,
                Severity = MorningInspectionSeverity.Warning,
                Title = _localization.GetFormat("Morning.StabilityTitle", snapshot.DeviceSN, snapshot.ChannelName),
                Evidence = _localization.GetFormat("Morning.StabilityEvidence",
                    snapshot.StdDev1h?.ToString("F4") ?? "--",
                    snapshot.DriftRate1h?.ToString("+0.0000;-0.0000") ?? "--",
                    snapshot.BaselineRatio.GetValueOrDefault().ToString("F2"),
                    snapshot.BaselineSampleCount),
                Recommendation = _localization.GetString("Morning.CheckStability"),
                DeviceSn = snapshot.DeviceSN,
                ChannelId = snapshot.ChannelId,
                MetricKind = snapshot.MetricKind,
                Stations = impact.Stations,
                Score = 50 + snapshot.BaselineRatio.GetValueOrDefault() * 10
            };
        }
    }

    private async Task<IEnumerable<MorningInspectionItem>> BuildSpecItemsAsync(CancellationToken cancellationToken)
    {
        var items = new List<MorningInspectionItem>();
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
        foreach (var channel in _channelCatalog.GetEnabledChannels().Where(channel => channel.AlarmDelta > 0))
        {
            var latest = await db.MeasurementRecords.AsNoTracking()
                .Where(record => record.ChannelId == channel.Id)
                .OrderByDescending(record => record.Timestamp)
                .FirstOrDefaultAsync(cancellationToken);
            if (latest == null) continue;
            var center = (channel.SpecPowerMin + channel.SpecPowerMax) / 2;
            var ratio = Math.Abs(latest.Power - center) / channel.AlarmDelta;
            if (ratio < 0.8 || ratio > 1.0) continue;
            var impact = TopologyImpactAnalyzer.Analyze(_topologySettings, channel.DeviceSN, channel.ChannelIndex);
            items.Add(new MorningInspectionItem
            {
                Id = $"spec:{channel.Id}",
                Category = MorningInspectionCategory.SpecApproach,
                Severity = MorningInspectionSeverity.Warning,
                Title = _localization.GetFormat("Morning.SpecTitle", channel.DeviceSN, channel.ChannelName),
                Evidence = _localization.GetFormat("Morning.SpecEvidence",
                    ratio.ToString("P0"), latest.Power.ToString("F3"), center.ToString("F3"), latest.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                Recommendation = _localization.GetString("Morning.CheckSpec"),
                DeviceSn = channel.DeviceSN,
                ChannelId = channel.Id,
                MetricKind = StabilityMetricKind.Power,
                Stations = impact.Stations,
                Score = 40 + ratio * 10
            });
        }
        return items;
    }

    private IEnumerable<MorningInspectionItem> BuildSourceItems(RuntimeHealthSnapshot health)
    {
        foreach (var source in health.Sources.Where(source => source.Level is RuntimeHealthLevel.Critical or RuntimeHealthLevel.Warning))
        {
            yield return new MorningInspectionItem
            {
                Id = $"source:{source.SourceKey}",
                Category = MorningInspectionCategory.SourceHealth,
                Severity = source.Level == RuntimeHealthLevel.Critical ? MorningInspectionSeverity.Critical : MorningInspectionSeverity.Warning,
                Title = _localization.GetFormat("Morning.SourceTitle", source.SourceKey),
                Evidence = _localization.GetFormat("Morning.SourceEvidence",
                    HealthReportBuilder.Format(source.LastSuccessAt), source.ConsecutiveFailures,
                    source.SilenceThreshold.TotalSeconds.ToString("F0")),
                Recommendation = _localization.GetString("Morning.CheckSource"),
                DeviceSn = source.DeviceSn,
                Score = source.Level == RuntimeHealthLevel.Critical ? 90 : 60
            };
        }
    }

    private IEnumerable<MorningInspectionItem> BuildExternalItems(RuntimeHealthSnapshot health, DateTimeOffset now)
    {
        if (health.Storage.Level == RuntimeHealthLevel.Critical)
        {
            yield return new MorningInspectionItem
            {
                Id = "storage",
                Category = MorningInspectionCategory.StorageHealth,
                Severity = MorningInspectionSeverity.Critical,
                Title = _localization.GetString("Morning.StorageTitle"),
                Evidence = health.Storage.Error ?? _localization.GetString("Morning.StorageSilent"),
                Recommendation = _localization.GetString("Morning.CheckStorage"),
                Score = 100
            };
        }
        if (health.Email.Level == RuntimeHealthLevel.Warning)
        {
            yield return new MorningInspectionItem
            {
                Id = "email",
                Category = MorningInspectionCategory.EmailHealth,
                Severity = MorningInspectionSeverity.Warning,
                Title = _localization.GetString("Morning.EmailTitle"),
                Evidence = health.Email.Error ?? _localization.GetString("Morning.EmailDegraded"),
                Recommendation = _localization.GetString("Morning.CheckEmail"),
                Score = 40
            };
        }
        var staleTms = health.TmsPendingCount > 0 && health.OldestTmsPendingAt.HasValue
            && now - health.OldestTmsPendingAt.Value > TimeSpan.FromHours(_options.TmsStaleHours);
        if (health.Tms.Level == RuntimeHealthLevel.Warning || staleTms)
        {
            yield return new MorningInspectionItem
            {
                Id = "tms",
                Category = MorningInspectionCategory.TmsHealth,
                Severity = MorningInspectionSeverity.Warning,
                Title = _localization.GetString("Morning.TmsTitle"),
                Evidence = _localization.GetFormat("Morning.TmsEvidence",
                    health.TmsPendingCount, HealthReportBuilder.Format(health.OldestTmsPendingAt), health.Tms.Error ?? "--"),
                Recommendation = _localization.GetString("Morning.CheckTms"),
                Score = staleTms ? 45 : 40
            };
        }
        if (_backupService.Status.State == DatabaseBackupState.Failed)
        {
            yield return new MorningInspectionItem
            {
                Id = "backup",
                Category = MorningInspectionCategory.BackupHealth,
                Severity = MorningInspectionSeverity.Warning,
                Title = _localization.GetString("Morning.BackupTitle"),
                Evidence = _backupService.Status.LastError ?? "--",
                Recommendation = _localization.GetString("Morning.CheckBackup"),
                Score = 30
            };
        }
        if (health.FreeDiskBytes.HasValue && health.FreeDiskBytes.Value < _options.LowDiskGb * 1024 * 1024 * 1024)
        {
            yield return new MorningInspectionItem
            {
                Id = "disk",
                Category = MorningInspectionCategory.DiskHealth,
                Severity = MorningInspectionSeverity.Warning,
                Title = _localization.GetString("Morning.DiskTitle"),
                Evidence = _localization.GetFormat("Morning.DiskEvidence", FormatGb(health.FreeDiskBytes.Value), _options.LowDiskGb),
                Recommendation = _localization.GetString("Morning.CheckDisk"),
                Score = 20
            };
        }
    }

    public async Task<string> ExportAsync(MorningInspectionReport report, CancellationToken cancellationToken = default)
    {
        var directory = Path.Combine(_paths.SupportPackageDirectory, "inspections");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"morning-inspection-{report.GeneratedAt:yyyyMMdd-HHmmss}.md");
        var builder = new StringBuilder();
        builder.AppendLine("# 晨检报告");
        builder.AppendLine();
        builder.AppendLine(_localization.GetFormat("Morning.Summary", report.ChannelCount, report.SourceCount, report.Items.Count));
        builder.AppendLine(_localization.GetFormat("Morning.GeneratedAt", report.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss")));
        builder.AppendLine();
        if (report.Items.Count == 0)
            builder.AppendLine(_localization.GetString("Morning.NoIssues"));
        foreach (var item in report.Items)
        {
            builder.AppendLine($"## {item.Title}");
            builder.AppendLine($"- {MorningInspectionText.Severity(item.Severity, _localization)} / {MorningInspectionText.Category(item.Category, _localization)}");
            builder.AppendLine($"- {item.Evidence}");
            builder.AppendLine($"- {item.Recommendation}");
            if (item.Stations.Count > 0)
                builder.AppendLine($"- 影响工位：{string.Join("、", item.Stations)}");
            builder.AppendLine();
        }
        await File.WriteAllTextAsync(path, builder.ToString(), Encoding.UTF8, cancellationToken);
        return path;
    }

    private int ChannelIndex(ChannelStabilitySnapshot snapshot) => WmAlarmChannelIds.TryDecode(snapshot.ChannelId, out var index)
        ? index
        : _channelCatalog.GetById(snapshot.ChannelId)?.ChannelIndex ?? 0;

    private static string FormatGb(long bytes) => (bytes / 1024.0 / 1024.0 / 1024.0).ToString("F2");
}
