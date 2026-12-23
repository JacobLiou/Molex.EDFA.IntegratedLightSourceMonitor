using System.Net.Http;
using System.Net.Http.Json;
using LightSourceMonitor.Data;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Config;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LightSourceMonitor.Services.Tms;

/// <summary>
/// TMS 上报服务（简单版契约，自设计）：
/// - 三流分型端点：POST {BaseUrl}/api/measurements/{pd|wm|wba}（每流独立游标，失败互不影响）
/// - Id 游标：成功推进并持久化（config/TmsConfig.json），重启不重传历史；失败不推进，下轮重试整窗
///   （at-least-once 简单语义，无幂等要求——真接口接入时在 IT 问题清单中确认去重语义）
/// - 双模式：Simulated（mock，不出网，模拟成功推进游标，全链路可离线演示）| Rest（真实 HTTP）
/// - 宿主：BackgroundService 周期执行（UploadIntervalSec 生效，下限 30s 防误配置）
/// 数据范围：PD / WM / WBA 全部三表。
/// </summary>
public class TmsUploadService : BackgroundService, ITmsService
{
    private const int BatchSize = 500;
    private const int MinIntervalSec = 30;
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(15);

    private readonly IServiceProvider _services;
    private readonly ILogger<TmsUploadService> _logger;
    private readonly HttpClient _httpClient;
    private readonly IRuntimeJsonConfigService _runtimeJsonConfig;
    private bool _cycleHadFailure;
    private string? _cycleFailureError;

    public string SyncStatusSummary { get; private set; } = Services.Localization.L10n.Get("Common.NotRun");
    public TmsSyncSnapshot SyncStatus { get; private set; } = new()
    {
        Summary = Services.Localization.L10n.Get("Common.NotRun")
    };

    public TmsUploadService(
        IServiceProvider services,
        ILogger<TmsUploadService> logger,
        IRuntimeJsonConfigService runtimeJsonConfig)
    {
        _services = services;
        _logger = logger;
        _httpClient = new HttpClient();
        _runtimeJsonConfig = runtimeJsonConfig;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("TmsUploadService started");
        var nextDelay = StartupGrace; // 启动宽限：先让采集跑起来

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(nextDelay, stoppingToken); }
            catch (OperationCanceledException) { break; }

            var intervalSec = 300;
            try
            {
                var config = await _runtimeJsonConfig.LoadTmsAsync(stoppingToken);
                intervalSec = Math.Max(MinIntervalSec, config.UploadIntervalSec);
            }
            catch (OperationCanceledException) { break; }
            catch { /* 配置读取失败沿用默认间隔 */ }

            nextDelay = TimeSpan.FromSeconds(intervalSec);

            try { await RunUploadCycleAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TMS upload cycle failed");
                SyncStatusSummary = Services.Localization.L10n.GetFormat("Tms.CycleError", ex.Message);
                SyncStatus = SyncStatus with { LastError = ex.Message, Summary = SyncStatusSummary };
            }
        }

        _logger.LogInformation("TmsUploadService stopped");
    }

    public async Task RunUploadCycleAsync(CancellationToken cancellationToken = default)
    {
        var config = await _runtimeJsonConfig.LoadTmsAsync(cancellationToken);

        if (!config.IsEnabled)
        {
            SyncStatusSummary = Services.Localization.L10n.Get("Tms.Disabled");
            SyncStatus = SyncStatus with { LastError = null, Summary = SyncStatusSummary };
            return;
        }

        SyncStatus = SyncStatus with { LastAttemptAt = DateTimeOffset.Now };
        var simulated = IsSimulatedMode(config);
        if (!simulated && string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            SyncStatusSummary = Services.Localization.L10n.Get("Tms.NoBaseUrl");
            SyncStatus = SyncStatus with { LastError = SyncStatusSummary, Summary = SyncStatusSummary };
            _logger.LogWarning("TMS upload skipped: Rest mode without BaseUrl");
            return;
        }

        _cycleHadFailure = false;
        _cycleFailureError = null;
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();

        var uploadedPd = await UploadPdAsync(db, config, simulated, cancellationToken);
        var uploadedWm = await UploadWmAsync(db, config, simulated, cancellationToken);
        var uploadedWba = await UploadWbaAsync(db, config, simulated, cancellationToken);
        var total = uploadedPd + uploadedWm + uploadedWba;

        if (total > 0)
            await _runtimeJsonConfig.SaveTmsAsync(config, cancellationToken);

        if (_cycleHadFailure)
        {
            SyncStatusSummary = Services.Localization.L10n.GetFormat("Tms.CycleError", _cycleFailureError);
            SyncStatus = SyncStatus with { LastError = _cycleFailureError, Summary = SyncStatusSummary };
            return;
        }

        if (total == 0)
        {
            SyncStatusSummary = Services.Localization.L10n.GetFormat("Tms.NoData",
                ModeText(simulated), config.LastPdSyncedId, config.LastWmSyncedId, config.LastWbaSyncedId);
            SyncStatus = SyncStatus with
            {
                LastSuccessAt = DateTimeOffset.Now,
                LastError = null,
                Summary = SyncStatusSummary
            };
            return;
        }

        SyncStatusSummary = Services.Localization.L10n.GetFormat("Tms.Uploaded",
            ModeText(simulated), uploadedPd, uploadedWm, uploadedWba, DateTime.Now.ToString("HH:mm:ss"));
        SyncStatus = SyncStatus with
        {
            LastSuccessAt = DateTimeOffset.Now,
            LastError = null,
            Summary = SyncStatusSummary
        };
        _logger.LogInformation(
            "TMS upload cycle done ({Mode}): PD={Pd}, WM={Wm}, WBA={Wba}",
            ModeText(simulated), uploadedPd, uploadedWm, uploadedWba);
    }

    public async Task<bool> TestConnectionAsync()
    {
        var tmsConfig = await _runtimeJsonConfig.LoadTmsAsync();

        if (IsSimulatedMode(tmsConfig))
        {
            _logger.LogInformation("TMS connection test: Simulated mode, treated as reachable");
            return true;
        }

        if (string.IsNullOrWhiteSpace(tmsConfig.BaseUrl))
            return false;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{tmsConfig.BaseUrl.TrimEnd('/')}/health");
            if (!string.IsNullOrEmpty(tmsConfig.ApiKey))
                request.Headers.Add("X-API-Key", tmsConfig.ApiKey);

            using var response = await _httpClient.SendAsync(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TMS connection test failed");
            return false;
        }
    }

    // ── 三流上传（结构同构：取批 → Rest 则 POST → 成功推进游标）────────────────

    private async Task<int> UploadPdAsync(MonitorDbContext db, TmsConfig config, bool simulated, CancellationToken ct)
    {
        var rows = await db.MeasurementRecords.AsNoTracking()
            .Where(r => r.Id > config.LastPdSyncedId)
            .OrderBy(r => r.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (rows.Count == 0) return 0;

        if (!simulated)
        {
            var payload = rows.Select(r => new
            {
                r.ChannelId,
                Timestamp = r.Timestamp.ToString("o"),
                PowerDbm = r.Power,
                WavelengthNm = r.Wavelength // PD 记录中为通道 Spec 标称值（采集占位），非实测波长
            });

            if (!await PostJsonAsync($"{config.BaseUrl.TrimEnd('/')}/api/measurements/pd", payload, config, ct))
                return 0;
        }

        config.LastPdSyncedId = rows[^1].Id;
        return rows.Count;
    }

    private async Task<int> UploadWmAsync(MonitorDbContext db, TmsConfig config, bool simulated, CancellationToken ct)
    {
        var rows = await db.WmMeasurementRecords.AsNoTracking()
            .Where(r => r.Id > config.LastWmSyncedId)
            .OrderBy(r => r.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (rows.Count == 0) return 0;

        if (!simulated)
        {
            var payload = rows.Select(r => new
            {
                r.ChannelIndex,
                r.QueryDeviceId,
                Timestamp = r.Timestamp.ToString("o"),
                r.WavelengthNm,
                r.WmPowerDbm,
                r.IsValid
            });

            if (!await PostJsonAsync($"{config.BaseUrl.TrimEnd('/')}/api/measurements/wm", payload, config, ct))
                return 0;
        }

        config.LastWmSyncedId = rows[^1].Id;
        return rows.Count;
    }

    private async Task<int> UploadWbaAsync(MonitorDbContext db, TmsConfig config, bool simulated, CancellationToken ct)
    {
        var rows = await db.WbaMeasurementRecords.AsNoTracking()
            .Where(r => r.Id > config.LastWbaSyncedId)
            .OrderBy(r => r.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (rows.Count == 0) return 0;

        if (!simulated)
        {
            var payload = rows.Select(r => new
            {
                r.DeviceSN,
                Timestamp = r.Timestamp.ToString("o"),
                Temperatures = new[] { r.Temperature0, r.Temperature1, r.Temperature2, r.Temperature3 },
                Voltages = new[] { r.Voltage0, r.Voltage1, r.Voltage2, r.Voltage3 },
                r.AtmospherePressure
            });

            if (!await PostJsonAsync($"{config.BaseUrl.TrimEnd('/')}/api/measurements/wba", payload, config, ct))
                return 0;
        }

        config.LastWbaSyncedId = rows[^1].Id;
        return rows.Count;
    }

    private async Task<bool> PostJsonAsync<T>(string url, T payload, TmsConfig config, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
            if (!string.IsNullOrEmpty(config.ApiKey))
                request.Headers.Add("X-API-Key", config.ApiKey);

            using var response = await _httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _cycleHadFailure = true;
                _cycleFailureError = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();
                _logger.LogWarning("TMS upload failed: {Url} -> {StatusCode}", url, response.StatusCode);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _cycleHadFailure = true;
            _cycleFailureError = ex.Message;
            _logger.LogError(ex, "TMS upload error: {Url}", url);
            return false;
        }
    }

    private static bool IsSimulatedMode(TmsConfig config) =>
        !string.Equals(config.Mode, "Rest", StringComparison.OrdinalIgnoreCase); // 缺省/未知值安全默认不出网

    private static string ModeText(bool simulated) => simulated ? "Simulated(mock)" : "Rest";
}
