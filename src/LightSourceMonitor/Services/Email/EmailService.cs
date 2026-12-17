using System.Net.Http;
using System.Net.Http.Json;
using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Config;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Services.Email;

public class EmailService : IEmailService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<EmailService> _logger;
    private readonly IRuntimeJsonConfigService _runtimeJsonConfig;
    private readonly IServiceScopeFactory _scopeFactory;

    public EmailService(
        IHttpClientFactory httpClientFactory,
        ILogger<EmailService> logger,
        IRuntimeJsonConfigService runtimeJsonConfig,
        IServiceScopeFactory scopeFactory)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _runtimeJsonConfig = runtimeJsonConfig;
        _scopeFactory = scopeFactory;
    }

    public async Task SendAlarmEmailAsync(
        AlarmEvent alarm,
        string? channelName = null,
        string? deviceSn = null,
        double? alarmThreshold = null,
        double? specMin = null,
        double? specMax = null)
    {
        var config = await GetEmailConfigAsync();
        if (config == null || string.IsNullOrWhiteSpace(config.ApiUrl))
        {
            _logger.LogDebug("Email API not configured, skipping alarm email");
            return;
        }

        if (alarm.Level < config.MinAlarmLevel)
            return;

        var levelText = alarm.Level == AlarmLevel.Critical ? "严重告警" : "警告";
        var deviceSnText = string.IsNullOrWhiteSpace(deviceSn) ? "未知设备" : deviceSn.Trim();
        var channelText = string.IsNullOrWhiteSpace(channelName) ? "未知通道" : channelName.Trim();
        var subject = $"[{levelText}] 集成光源监控 - {alarm.AlarmType}";
        var bodyLines = new[]
        {
            $"时间: {alarm.OccurredAt:yyyy-MM-dd HH:mm:ss}",
            $"等级: {levelText}",
            $"告警类型: {alarm.AlarmType}",
            $"设备SN: {deviceSnText}",
            $"通道名称: {channelText}",
            $"统一告警阈值: {(alarmThreshold ?? 0.15):F3}",
            $"测量值: {alarm.MeasuredValue:F3}",
            $"Spec值: {alarm.SpecValue:F3}",
            $"Delta值: {alarm.Delta:F3}"
        };
        var bodyLineList = bodyLines.ToList();
        if (specMin.HasValue && specMax.HasValue)
        {
            bodyLineList.Add($"下限: {specMin.Value:F3}");
            bodyLineList.Add($"上限: {specMax.Value:F3}");
        }

        // 纯文本趋势摘要（公司邮件 API 仅支持文本，无法附图）
        bodyLineList.AddRange(await BuildTrendSummaryAsync(alarm));

        var payload = new
        {
            // 收件人全部集结进同一封邮件，分号分隔
            To = string.Join(";", EmailConfig.SplitRecipients(config.Recipients)),
            Subject = subject,
            Body = string.Join("<br/>", bodyLineList)
        };

        var client = _httpClientFactory.CreateClient(nameof(EmailService));
        using var response = await client.PostAsJsonAsync(config.ApiUrl, payload);
        var responseBody = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"邮件 API 调用失败: {(int)response.StatusCode} {response.ReasonPhrase} {responseBody}".Trim());
        }

        _logger.LogInformation("Alarm email sent by HTTP API for channel {ChannelName} ({ChannelId})", channelText, alarm.ChannelId);
    }

    public async Task SendTestEmailAsync()
    {
        var testAlarm = new AlarmEvent
        {
            OccurredAt = DateTime.Now,
            AlarmType = AlarmType.PowerDrift,
            Level = AlarmLevel.Critical,
            MeasuredValue = -12.345,
            SpecValue = -12.000,
            Delta = 0.345,
            ChannelId = 0
        };
        await SendAlarmEmailAsync(testAlarm, "测试通道", "TEST-SN-001", 0.15, -12.200, -11.800);
    }

    /// <summary>
    /// 从 DB 查询告警通道近 1 小时采样，生成纯文本趋势摘要（min/max/均值 + 漂移方向）。
    /// PD 通道（ChannelId ≥ 0）查 MeasurementRecords，按告警类型取功率或波长；
    /// WM 通道（WmAlarmChannelIds 编码的负 ID）查 WmMeasurementRecords 波长。
    /// 查询失败不影响邮件发送（返回空摘要）。
    /// </summary>
    private async Task<List<string>> BuildTrendSummaryAsync(AlarmEvent alarm)
    {
        try
        {
            var since = DateTime.Now.AddHours(-1);
            List<double> values;
            string metric;

            if (WmAlarmChannelIds.TryDecode(alarm.ChannelId, out var wmChannelIndex))
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
                values = await db.WmMeasurementRecords
                    .Where(r => r.ChannelIndex == wmChannelIndex && r.IsValid && r.Timestamp >= since)
                    .OrderBy(r => r.Timestamp)
                    .Select(r => r.WavelengthNm)
                    .ToListAsync();
                metric = "波长 (nm)";
            }
            else if (alarm.ChannelId >= 0)
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
                var isPower = alarm.AlarmType != AlarmType.WavelengthDrift;
                values = await db.MeasurementRecords
                    .Where(r => r.ChannelId == alarm.ChannelId && r.Timestamp >= since)
                    .OrderBy(r => r.Timestamp)
                    .Select(r => isPower ? r.Power : r.Wavelength)
                    .ToListAsync();
                metric = isPower ? "功率 (dBm)" : "波长 (nm)";
            }
            else
            {
                return new List<string>();
            }

            if (values.Count < 2)
                return new List<string> { "近1小时趋势: 数据不足（少于 2 个采样点）" };

            var min = values.Min();
            var max = values.Max();
            var mean = values.Average();

            // 标准差（样本，n-1）——抖动量化：噪声底 / 波动幅度（Intension §2.5 零号意图的最小落地）
            var std = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));

            // 漂移方向：前半程均值 vs 后半程均值（时间升序）；变化幅度 < 10% 量程视为平稳
            var half = values.Count / 2;
            var firstHalf = values.Take(half).Average();
            var secondHalf = values.Skip(half).Average();
            var drift = secondHalf - firstHalf;
            var direction = Math.Abs(drift) <= Math.Max((max - min) * 0.1, 1e-9) ? "平稳" : drift > 0 ? "上升" : "下降";

            var lines = new List<string>
            {
                $"近1小时{metric}趋势 ({values.Count} 点): 最小 {min:F3} / 平均 {mean:F3} / 最大 {max:F3} / 标准差 {std:F3}",
                $"漂移方向: {direction}（前半程均值 {firstHalf:F3} → 后半程均值 {secondHalf:F3}，差 {drift:+0.000;-0.000}）"
            };

            _logger.LogInformation(
                "Trend summary for channel {ChannelId}: {Summary}",
                alarm.ChannelId,
                string.Join(" | ", lines));

            return lines;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to build trend summary for channel {ChannelId}", alarm.ChannelId);
            return new List<string>();
        }
    }

    private async Task<EmailConfig?> GetEmailConfigAsync()
    {
        try
        {
            return await _runtimeJsonConfig.LoadEmailAsync();
        }
        catch
        {
            return null;
        }
    }
}
