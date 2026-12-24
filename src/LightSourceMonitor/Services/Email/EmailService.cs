using System.Net.Http;
using System.Net.Http.Json;
using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Email;

public class EmailService : IEmailService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<EmailService> _logger;
    private readonly IRuntimeJsonConfigService _runtimeJsonConfig;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILocalizationService _localization;
    private readonly DriverSettings _driverSettings;
    private readonly IMaintenanceService _maintenanceService;
    private readonly object _deliveryLock = new();
    private EmailDeliverySnapshot _deliveryStatus = new();

    public EmailDeliverySnapshot DeliveryStatus
    {
        get { lock (_deliveryLock) return _deliveryStatus; }
    }

    public EmailService(
        IHttpClientFactory httpClientFactory,
        ILogger<EmailService> logger,
        IRuntimeJsonConfigService runtimeJsonConfig,
        IServiceScopeFactory scopeFactory,
        ILocalizationService localization,
        IOptions<DriverSettings> driverOptions,
        IMaintenanceService maintenanceService)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _runtimeJsonConfig = runtimeJsonConfig;
        _scopeFactory = scopeFactory;
        _localization = localization;
        _driverSettings = driverOptions.Value;
        _maintenanceService = maintenanceService;
    }

    public async Task<bool> SendAlarmEmailAsync(
        AlarmEvent alarm,
        string? channelName = null,
        string? deviceSn = null,
        double? alarmThreshold = null,
        double? specMin = null,
        double? specMax = null)
    {
        var config = await GetEmailConfigAsync();
        if (await _maintenanceService.IsSuppressedAsync())
            return RecordSkipped("Alarm", "MaintenanceWindow");
        if (IsSimulatedSendBlocked(config))
            return RecordSkipped("Alarm");
        if (config == null || string.IsNullOrWhiteSpace(config.ApiUrl))
        {
            _logger.LogDebug("Email API not configured, skipping alarm email");
            return false;
        }

        if (alarm.Level < config.MinAlarmLevel)
            return false;

        var levelText = alarm.Level == AlarmLevel.Critical
            ? _localization.GetString("Email.LevelCritical")
            : _localization.GetString("Email.LevelWarning");
        var deviceSnText = string.IsNullOrWhiteSpace(deviceSn)
            ? _localization.GetString("Common.UnknownDevice")
            : deviceSn.Trim();
        var channelText = string.IsNullOrWhiteSpace(channelName)
            ? _localization.GetString("Common.UnknownChannel")
            : channelName.Trim();
        var typeText = alarm.AlarmType switch
        {
            AlarmType.PowerDrift => _localization.GetString("Alarm.Type.PowerDrift"),
            AlarmType.WavelengthDrift => _localization.GetString("Alarm.Type.WavelengthDrift"),
            AlarmType.DeviceOffline => _localization.GetString("Alarm.Type.DeviceOffline"),
            AlarmType.StabilityDegraded => _localization.GetString("Alarm.Type.StabilityDegraded"),
            _ => alarm.AlarmType.ToString()
        };
        var subject = _localization.GetFormat("Email.Subject", levelText, typeText);
        var bodyLines = new[]
        {
            _localization.GetFormat("Email.Time", alarm.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss")),
            _localization.GetFormat("Email.Level", levelText),
            _localization.GetFormat("Email.Type", typeText),
            _localization.GetFormat("Email.DeviceSn", deviceSnText),
            _localization.GetFormat("Email.ChannelName", channelText),
            _localization.GetFormat("Email.Threshold", (alarmThreshold ?? 0.15).ToString("F3")),
            _localization.GetFormat("Email.Measured", alarm.MeasuredValue.ToString("F3")),
            _localization.GetFormat("Email.Spec", alarm.SpecValue.ToString("F3")),
            _localization.GetFormat("Email.Delta", alarm.Delta.ToString("F3"))
        };
        var bodyLineList = bodyLines.ToList();
        if (specMin.HasValue && specMax.HasValue)
        {
            bodyLineList.Add(_localization.GetFormat("Email.LowerLimit", specMin.Value.ToString("F3")));
            bodyLineList.Add(_localization.GetFormat("Email.UpperLimit", specMax.Value.ToString("F3")));
        }

        // 纯文本趋势摘要（公司邮件 API 仅支持文本，无法附图）
        bodyLineList.AddRange(await BuildTrendSummaryAsync(alarm));

        var sent = await SendPayloadAsync(config, subject, bodyLineList, "Alarm", CancellationToken.None);
        _logger.LogInformation("Alarm email sent by HTTP API for channel {ChannelName} ({ChannelId})", channelText, alarm.ChannelId);
        return sent;
    }

    public async Task<bool> SendAlarmDigestAsync(AlarmDigest digest, CancellationToken cancellationToken = default)
    {
        var config = await GetEmailConfigAsync();
        if (await _maintenanceService.IsSuppressedAsync())
            return RecordSkipped("AlarmDigest", "MaintenanceWindow");
        if (IsSimulatedSendBlocked(config))
            return RecordSkipped("AlarmDigest");
        if (config == null || string.IsNullOrWhiteSpace(config.ApiUrl) || digest.Level < config.MinAlarmLevel)
            return false;

        var levelText = digest.Level == AlarmLevel.Critical
            ? _localization.GetString("Email.LevelCritical")
            : _localization.GetString("Email.LevelWarning");
        var typeText = digest.AlarmType switch
        {
            AlarmType.PowerDrift => _localization.GetString("Alarm.Type.PowerDrift"),
            AlarmType.WavelengthDrift => _localization.GetString("Alarm.Type.WavelengthDrift"),
            AlarmType.DeviceOffline => _localization.GetString("Alarm.Type.DeviceOffline"),
            AlarmType.StabilityDegraded => _localization.GetString("Alarm.Type.StabilityDegraded"),
            _ => digest.AlarmType.ToString()
        };
        var phaseText = _localization.GetString(digest.Phase switch
        {
            AlarmNotificationPhase.Started => "Email.PhaseStarted",
            AlarmNotificationPhase.Escalated => "Email.PhaseEscalated",
            _ => "Email.PhaseRecovered"
        });
        var subject = digest.Phase == AlarmNotificationPhase.Recovered
            ? _localization.GetFormat("Email.DigestRecoverySubject", typeText, digest.Items.Count)
            : _localization.GetFormat("Email.Subject", levelText, $"{typeText} · {phaseText} ({digest.Items.Count})");
        var bodyLines = new List<string>
        {
            _localization.GetFormat("Email.Time", digest.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss")),
            _localization.GetFormat("Email.Level", levelText),
            _localization.GetFormat("Email.Type", typeText),
            _localization.GetFormat("Email.DeviceSn", digest.DeviceSn),
            _localization.GetFormat("Email.DigestPhase", phaseText),
            _localization.GetFormat("Email.DigestCount", digest.Items.Count)
        };

        foreach (var item in digest.Items.Take(10))
        {
            var alarm = item.Alarm;
            var duration = alarm.ResolvedAt.HasValue
                ? (alarm.ResolvedAt.Value - alarm.OccurredAt).ToString(@"hh\:mm\:ss")
                : "--";
            bodyLines.Add(_localization.GetFormat("Email.DigestChannelLine",
                item.ChannelName, alarm.MeasuredValue.ToString("F3"), alarm.SpecValue.ToString("F3"),
                alarm.Delta.ToString("F3"), duration));
        }
        if (digest.Items.Count > 10)
            bodyLines.Add(_localization.GetFormat("Email.DigestMore", digest.Items.Count - 10));
        if (digest.Items.Count > 0)
            bodyLines.AddRange(await BuildTrendSummaryAsync(digest.Items[0].Alarm));

        return await SendPayloadAsync(config, subject, bodyLines, "AlarmDigest", cancellationToken);
    }

    public async Task<bool> SendTestEmailAsync()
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
        return await SendAlarmEmailAsync(testAlarm,
            _localization.GetString("Email.TestChannel"), "TEST-SN-001", 0.15, -12.200, -11.800);
    }

    public async Task<bool> SendHealthEmailAsync(string subject, string plainTextBody,
        CancellationToken cancellationToken = default)
    {
        var config = await GetEmailConfigAsync();
        if (await _maintenanceService.IsSuppressedAsync())
            return RecordSkipped("Health", "MaintenanceWindow");
        if (IsSimulatedSendBlocked(config))
            return RecordSkipped("Health");
        if (config == null || string.IsNullOrWhiteSpace(config.ApiUrl)
            || EmailConfig.SplitRecipients(config.Recipients).Count == 0)
        {
            var ex = new InvalidOperationException(_localization.GetString("Email.NotConfigured"));
            RecordAttempt("Health");
            RecordFailure(ex);
            throw ex;
        }

        var bodyLines = plainTextBody.Replace("\r\n", "\n").Split('\n')
            .Select(line => System.Net.WebUtility.HtmlEncode(line) ?? "");
        return await SendPayloadAsync(config, subject, bodyLines, "Health", cancellationToken);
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
                metric = _localization.GetString("Email.MetricWl");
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
                metric = isPower
                    ? _localization.GetString("Email.MetricPwr")
                    : _localization.GetString("Email.MetricWl");
            }
            else
            {
                return new List<string>();
            }

            if (values.Count < 2)
                return new List<string> { _localization.GetString("Email.TrendInsufficient") };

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
            var directionKey = Math.Abs(drift) <= Math.Max((max - min) * 0.1, 1e-9)
                ? "Email.DriftStable"
                : drift > 0 ? "Email.DriftUp" : "Email.DriftDown";
            var direction = _localization.GetString(directionKey);

            var lines = new List<string>
            {
                _localization.GetFormat("Email.TrendLine", metric, values.Count,
                    min.ToString("F3"), mean.ToString("F3"), max.ToString("F3"), std.ToString("F3")),
                _localization.GetFormat("Email.DriftLine", direction,
                    firstHalf.ToString("F3"), secondHalf.ToString("F3"),
                    drift.ToString("+0.000;-0.000"))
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

    private async Task<bool> SendPayloadAsync(EmailConfig config, string subject, IEnumerable<string> bodyLines,
        string operation, CancellationToken cancellationToken)
    {
        RecordAttempt(operation);
        try
        {
            var payload = new
            {
                To = string.Join(";", EmailConfig.SplitRecipients(config.Recipients)),
                Subject = subject,
                Body = string.Join("<br/>", bodyLines)
            };

            var client = _httpClientFactory.CreateClient(nameof(EmailService));
            using var response = await client.PostAsJsonAsync(config.ApiUrl, payload, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    _localization.GetFormat("Email.ApiFailed", $"{(int)response.StatusCode} {response.ReasonPhrase} {responseBody}".Trim()));
            }

            lock (_deliveryLock)
            {
                _deliveryStatus = _deliveryStatus with
                {
                    LastSuccessAt = DateTimeOffset.Now,
                    LastError = null,
                    LastSkippedReason = "",
                    ConsecutiveFailures = 0
                };
            }
            return true;
        }
        catch (Exception ex)
        {
            RecordFailure(ex);
            throw;
        }
    }

    private bool IsSimulatedSendBlocked(EmailConfig? config) =>
        string.Equals(_driverSettings.Mode, "Simulated", StringComparison.OrdinalIgnoreCase)
        && !(config?.AllowExternalSendInSimulated ?? false);

    private bool RecordSkipped(string operation, string reason = "SimulatedExternalSendDisabled")
    {
        lock (_deliveryLock)
        {
            _deliveryStatus = _deliveryStatus with
            {
                Operation = operation,
                LastError = null,
                LastSkippedReason = reason
            };
        }
        _logger.LogInformation("Email send skipped: operation={Operation}, reason={Reason}", operation, reason);
        return false;
    }

    private void RecordAttempt(string operation)
    {
        lock (_deliveryLock)
        {
            _deliveryStatus = _deliveryStatus with
            {
                LastAttemptAt = DateTimeOffset.Now,
                Operation = operation,
                LastSkippedReason = ""
            };
        }
    }

    private void RecordFailure(Exception ex)
    {
        lock (_deliveryLock)
        {
            _deliveryStatus = _deliveryStatus with
            {
                LastError = ex.Message,
                LastSkippedReason = "",
                ConsecutiveFailures = _deliveryStatus.ConsecutiveFailures + 1
            };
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
