using System.IO;
using System.Text;
using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Runtime;
using LightSourceMonitor.Services.Support;
using LightSourceMonitor.Services.Topology;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Incident;

public sealed class IncidentDetailService : IIncidentDetailService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IChannelCatalog _channelCatalog;
    private readonly WavelengthServiceSettings _wmSettings;
    private readonly TopologySettings _topologySettings;
    private readonly IRuntimePaths _paths;
    private readonly IBuildInfoService _buildInfoService;
    private readonly ILocalizationService _localization;
    private readonly IncidentAnalysisOptions _analysisOptions;

    public IncidentDetailService(
        IServiceScopeFactory scopeFactory,
        IChannelCatalog channelCatalog,
        IOptions<WavelengthServiceSettings> wmOptions,
        IOptions<TopologySettings> topologyOptions,
        IRuntimePaths paths,
        IBuildInfoService buildInfoService,
        ILocalizationService localization,
        IOptions<IncidentAnalysisOptions> analysisOptions)
    {
        _scopeFactory = scopeFactory;
        _channelCatalog = channelCatalog;
        _wmSettings = wmOptions.Value;
        _topologySettings = topologyOptions.Value;
        _paths = paths;
        _buildInfoService = buildInfoService;
        _localization = localization;
        _analysisOptions = analysisOptions.Value;
    }

    public async Task<IncidentDetailModel> GetAsync(long incidentId, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
        var incident = await db.AlarmEvents.AsNoTracking().SingleAsync(item => item.Id == incidentId, cancellationToken);
        var (deviceSn, channelName, channelIndex) = ResolveChannel(incident.ChannelId);
        var impact = TopologyImpactAnalyzer.Analyze(_topologySettings, deviceSn, channelIndex);
        var end = incident.ResolvedAt ?? incident.OccurredAt.AddHours(1);
        var from = incident.OccurredAt.AddMinutes(-15);
        var to = end.AddMinutes(15);
        var notifications = await db.AlarmNotificationRecords.AsNoTracking()
            .Where(item => item.AlarmEventId == incidentId)
            .OrderBy(item => item.OccurredAt)
            .ToListAsync(cancellationToken);
        var otherIncidents = await db.AlarmEvents.AsNoTracking()
            .Where(item => item.ChannelId != incident.ChannelId
                && item.OccurredAt >= from && item.OccurredAt <= to)
            .OrderBy(item => item.OccurredAt)
            .Take(10)
            .ToListAsync(cancellationToken);
        var wba = await db.WbaMeasurementRecords.AsNoTracking()
            .Where(item => item.Timestamp >= from && item.Timestamp <= to)
            .OrderBy(item => item.Timestamp)
            .ToListAsync(cancellationToken);
        var environment = BuildEnvironmentChange(wba);
        var stabilityContext = await db.ChannelStabilityRecords.AsNoTracking()
            .Where(item => item.ChannelId == incident.ChannelId
                && item.Timestamp >= from && item.Timestamp <= to)
            .OrderByDescending(item => item.Timestamp)
            .FirstOrDefaultAsync(cancellationToken);
        var timeline = BuildTimeline(incident, notifications);
        var detail = new IncidentDetailModel
        {
            Incident = incident,
            DeviceSn = deviceSn,
            ChannelName = channelName,
            RackName = impact.RackName,
            Stations = impact.Stations,
            EnvironmentSummary = BuildEnvironmentSummary(wba, environment),
            Environment = environment,
            StabilityContext = stabilityContext,
            OtherIncidents = otherIncidents,
            Notifications = notifications,
            Timeline = timeline,
            Duration = end - incident.OccurredAt
        };
        return detail with { Analysis = IncidentAnalysisBuilder.Build(detail, _analysisOptions, _localization) };
    }

    public async Task<IncidentDetailModel> AcknowledgeAsync(long incidentId, string note, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
        var incident = await db.AlarmEvents.SingleAsync(item => item.Id == incidentId, cancellationToken);
        incident.AcknowledgedAt ??= DateTime.Now;
        incident.AcknowledgedBy = string.IsNullOrWhiteSpace(Environment.UserName) ? "local" : Environment.UserName;
        incident.AckNote = (note ?? "").Trim();
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(incidentId, cancellationToken);
    }

    public async Task<string> ExportAsync(long incidentId, CancellationToken cancellationToken = default)
    {
        var detail = await GetAsync(incidentId, cancellationToken);
        var directory = Path.Combine(_paths.SupportPackageDirectory, "incidents");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"incident-{incidentId}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        await File.WriteAllTextAsync(path, BuildReport(detail), Encoding.UTF8, cancellationToken);
        return path;
    }

    private (string DeviceSn, string ChannelName, int ChannelIndex) ResolveChannel(int channelId)
    {
        if (WmAlarmChannelIds.TryDecode(channelId, out var index)
            && _wmSettings.ResolveChannelSpec(index) is { } spec)
        {
            var name = string.IsNullOrWhiteSpace(spec.ChannelName) ? $"WM-CH{index}" : spec.ChannelName;
            return (string.IsNullOrWhiteSpace(_wmSettings.QueryDeviceId) ? "WM" : _wmSettings.QueryDeviceId, name, index);
        }

        var channel = _channelCatalog.GetById(channelId);
        return channel == null
            ? ("", channelId.ToString(), -1)
            : (channel.DeviceSN, channel.ChannelName, channel.ChannelIndex);
    }

    private static List<IncidentTimelineItem> BuildTimeline(AlarmEvent incident,
        IReadOnlyCollection<AlarmNotificationRecord> notifications)
    {
        var items = new List<IncidentTimelineItem>
        {
            new(incident.OccurredAt, "Started", "事件开始", $"测量 {incident.MeasuredValue:F3} / Spec {incident.SpecValue:F3}")
        };
        if (incident.EscalatedAt.HasValue)
            items.Add(new IncidentTimelineItem(incident.EscalatedAt.Value, "Escalated", "升级", $"级别提升为 {incident.Level}，峰值 {incident.Delta:F3}"));
        if (incident.AcknowledgedAt.HasValue)
            items.Add(new IncidentTimelineItem(incident.AcknowledgedAt.Value, "Acknowledged", "确认", $"{incident.AcknowledgedBy}：{incident.AckNote}"));
        foreach (var notification in notifications)
            items.Add(new IncidentTimelineItem(notification.OccurredAt, "Notification", $"通知 · {notification.Phase}",
                $"{notification.Status} {notification.Reason}".Trim()));
        if (incident.ResolvedAt.HasValue)
            items.Add(new IncidentTimelineItem(incident.ResolvedAt.Value, "Recovered", "恢复", "由真实测量确认恢复"));
        return items.OrderBy(item => item.Timestamp).ToList();
    }

    private static EnvironmentChange? BuildEnvironmentChange(IReadOnlyList<WbaMeasurementRecord> records)
    {
        if (records.Count == 0) return null;
        var first = records[0];
        var last = records[^1];
        double Temp(WbaMeasurementRecord record, int index) => index switch
        {
            0 => record.Temperature0,
            1 => record.Temperature1,
            2 => record.Temperature2,
            _ => record.Temperature3
        };
        double Voltage(WbaMeasurementRecord record, int index) => index switch
        {
            0 => record.Voltage0,
            1 => record.Voltage1,
            2 => record.Voltage2,
            _ => record.Voltage3
        };
        var firstTemp = Enumerable.Range(0, 4).Average(index => Temp(first, index));
        var lastTemp = Enumerable.Range(0, 4).Average(index => Temp(last, index));
        var firstVoltage = Enumerable.Range(0, 4).Average(index => Voltage(first, index));
        var lastVoltage = Enumerable.Range(0, 4).Average(index => Voltage(last, index));
        return new EnvironmentChange
        {
            SampleCount = records.Count,
            AverageTemperatureDelta = lastTemp - firstTemp,
            AverageVoltageDelta = lastVoltage - firstVoltage,
            PressureDelta = last.AtmospherePressure - first.AtmospherePressure
        };
    }

    private string BuildEnvironmentSummary(IReadOnlyList<WbaMeasurementRecord> records, EnvironmentChange? change)
    {
        if (change == null)
            return _localization.GetString("Incident.EnvironmentEmpty");
        var first = records[0];
        var last = records[^1];
        double Temp(WbaMeasurementRecord record, int index) => index switch
        {
            0 => record.Temperature0,
            1 => record.Temperature1,
            2 => record.Temperature2,
            _ => record.Temperature3
        };
        double Voltage(WbaMeasurementRecord record, int index) => index switch
        {
            0 => record.Voltage0,
            1 => record.Voltage1,
            2 => record.Voltage2,
            _ => record.Voltage3
        };
        var firstTemp = Enumerable.Range(0, 4).Average(index => Temp(first, index));
        var lastTemp = Enumerable.Range(0, 4).Average(index => Temp(last, index));
        var firstVoltage = Enumerable.Range(0, 4).Average(index => Voltage(first, index));
        var lastVoltage = Enumerable.Range(0, 4).Average(index => Voltage(last, index));
        return _localization.GetFormat("Incident.EnvironmentSummary", records.Count,
            firstTemp.ToString("F2"), lastTemp.ToString("F2"), change.AverageTemperatureDelta.ToString("+0.00;-0.00"),
            firstVoltage.ToString("F2"), lastVoltage.ToString("F2"), change.AverageVoltageDelta.ToString("+0.00;-0.00"),
            first.AtmospherePressure.ToString("F2"), last.AtmospherePressure.ToString("F2"),
            change.PressureDelta.ToString("+0.00;-0.00"));
    }

    private string BuildReport(IncidentDetailModel detail)
    {
        var incident = detail.Incident;
        var builder = new StringBuilder();
        builder.AppendLine($"# 事件报告 #{incident.Id}");
        builder.AppendLine();
        builder.AppendLine($"- 产品版本：{_buildInfoService.Current.InformationalVersion}");
        builder.AppendLine($"- 导出时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"- 设备 / 通道：{detail.DeviceSn} / {detail.ChannelName}");
        builder.AppendLine($"- 机柜：{(string.IsNullOrWhiteSpace(detail.RackName) ? "未关联" : detail.RackName)}");
        builder.AppendLine($"- 影响工位：{(detail.Stations.Count == 0 ? "未关联" : string.Join("、", detail.Stations))}");
        builder.AppendLine($"- 类型 / 级别：{incident.AlarmType} / {incident.Level}");
        builder.AppendLine($"- 开始时间：{incident.OccurredAt:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"- 恢复时间：{incident.ResolvedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "未恢复"}");
        builder.AppendLine($"- 持续时间：{detail.Duration}");
        builder.AppendLine($"- 峰值偏差：{incident.Delta:F3}");
        builder.AppendLine($"- Ack：{incident.AcknowledgedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "未确认"} / {incident.AcknowledgedBy}");
        builder.AppendLine($"- 处置备注：{incident.AckNote}");
        builder.AppendLine();
        builder.AppendLine("## 时间线");
        foreach (var item in detail.Timeline)
            builder.AppendLine($"- {item.Timestamp:yyyy-MM-dd HH:mm:ss} · {item.Title} · {item.Details}");
        builder.AppendLine();
        builder.AppendLine("## 同期环境");
        builder.AppendLine(detail.EnvironmentSummary);
        builder.AppendLine();
        if (detail.Analysis != null)
        {
            builder.AppendLine("## 分析与建议检查");
            builder.AppendLine(detail.Analysis.Phenomenon);
            builder.AppendLine("### 证据");
            foreach (var evidence in detail.Analysis.Evidence)
                builder.AppendLine($"- {evidence}");
            builder.AppendLine("### 建议检查");
            foreach (var recommendation in detail.Analysis.Recommendations)
                builder.AppendLine($"- {recommendation}");
            builder.AppendLine();
        }
        builder.AppendLine("## 同期其他事件");
        if (detail.OtherIncidents.Count == 0)
            builder.AppendLine("无");
        foreach (var other in detail.OtherIncidents)
            builder.AppendLine($"- {other.OccurredAt:yyyy-MM-dd HH:mm:ss} · {other.AlarmType} · {other.Level} · 通道 {other.ChannelId}");
        builder.AppendLine();
        builder.AppendLine("## 通知记录");
        if (detail.Notifications.Count == 0)
            builder.AppendLine("暂无通知记录（早期事件或未进入通知阶段）。");
        foreach (var notification in detail.Notifications)
            builder.AppendLine($"- {notification.OccurredAt:yyyy-MM-dd HH:mm:ss} · {notification.Phase} · {notification.Status} · {notification.Reason} · Digest {notification.DigestId}");
        return builder.ToString();
    }
}
