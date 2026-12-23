using System.IO;
using LightSourceMonitor.Data;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Email;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Tms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.Services.Health;

public sealed class RuntimeHealthService : BackgroundService, IRuntimeHealthService
{
    private static readonly TimeSpan EvaluationInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ExternalRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HealthAlertThrottle = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan DailyRetryInterval = TimeSpan.FromMinutes(15);

    private readonly IAcquisitionService _acquisitionService;
    private readonly IEmailService _emailService;
    private readonly ITmsService _tmsService;
    private readonly IRuntimeJsonConfigService _configService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILocalizationService _localization;
    private readonly ILogger<RuntimeHealthService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly WavelengthServiceSettings _wmSettings;
    private readonly string _driverMode;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Dictionary<string, SourceHealthState> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<StorageStreamKind, StorageHealthState> _storage = new();
    private readonly HashSet<StorageStreamKind> _enabledStorageStreams = new();
    private readonly Dictionary<string, DateTimeOffset> _nextAlertAttempts = new(StringComparer.OrdinalIgnoreCase);

    private RuntimeHealthSnapshot _currentSnapshot;
    private EmailConfig _emailConfig = new();
    private TmsConfig _tmsConfig = new();
    private DateTimeOffset _lastExternalRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset _nextDailyAttempt = DateTimeOffset.MinValue;
    private Task? _notificationTask;
    private bool _externalLoaded;
    private long _databaseSizeBytes;
    private long? _freeDiskBytes;
    private int _tmsPendingCount;
    private DateTimeOffset? _oldestTmsPendingAt;
    private int _alarmCount24h;
    private int _criticalAlarmCount24h;

    public event Action<RuntimeHealthSnapshot>? SnapshotChanged;

    public RuntimeHealthSnapshot CurrentSnapshot
    {
        get { lock (_gate) return _currentSnapshot; }
    }

    public RuntimeHealthService(
        IAcquisitionService acquisitionService,
        IEmailService emailService,
        ITmsService tmsService,
        IRuntimeJsonConfigService configService,
        IServiceScopeFactory scopeFactory,
        ILocalizationService localization,
        IOptions<DriverSettings> driverOptions,
        IOptions<WavelengthServiceSettings> wmOptions,
        ILogger<RuntimeHealthService> logger,
        TimeProvider timeProvider)
    {
        _acquisitionService = acquisitionService;
        _emailService = emailService;
        _tmsService = tmsService;
        _configService = configService;
        _scopeFactory = scopeFactory;
        _localization = localization;
        _logger = logger;
        _timeProvider = timeProvider;
        _wmSettings = wmOptions.Value;

        var startedAt = _timeProvider.GetLocalNow();
        var driver = driverOptions.Value;
        _driverMode = driver.Mode;
        foreach (var device in driver.GetEffectiveDevices().Where(d => d.Channels.Any(c => c.IsEnabled)))
            AddSource($"PD:{device.DeviceSN}", AcquisitionSourceKind.Pd, device.DeviceSN, startedAt);
        if (_wmSettings.TableChannelCount > 0)
            AddSource("WM", AcquisitionSourceKind.Wm,
                string.IsNullOrWhiteSpace(_wmSettings.QueryDeviceId) ? "WM" : _wmSettings.QueryDeviceId, startedAt);
        foreach (var device in driver.GetEffectiveWbaDevices())
            AddSource($"WBA:{device.DeviceSN}", AcquisitionSourceKind.Wba, device.DeviceSN, startedAt);

        foreach (var stream in Enum.GetValues<StorageStreamKind>())
            _storage[stream] = new StorageHealthState { Stream = stream };
        foreach (var source in _sources.Values)
            _enabledStorageStreams.Add(ToStorageStream(source.Kind));

        _currentSnapshot = RuntimeHealthSnapshot.Initial(startedAt);
        _acquisitionService.SourceSampleCompleted += OnSourceSampleCompleted;
        _acquisitionService.StorageWriteCompleted += OnStorageWriteCompleted;
    }

    private void AddSource(string key, AcquisitionSourceKind kind, string deviceSn, DateTimeOffset startedAt) =>
        _sources[key] = new SourceHealthState
        {
            SourceKey = key,
            Kind = kind,
            DeviceSn = deviceSn,
            StartedAt = startedAt,
            ExpectedInterval = TimeSpan.FromMilliseconds(Math.Max(100, _acquisitionService.SamplingIntervalMs))
        };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await RefreshAsync(stoppingToken); }
        catch (Exception ex) { _logger.LogWarning(ex, "Initial runtime health refresh failed"); }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = _timeProvider.GetLocalNow();
                PublishSnapshot(now);
                if (now - _lastExternalRefresh >= ExternalRefreshInterval)
                    await RefreshAsync(stoppingToken);

                if (_notificationTask?.IsCompleted != false)
                    _notificationTask = _externalLoaded ? ProcessNotificationsAsync(CurrentSnapshot, stoppingToken) : null;

                await Task.Delay(EvaluationInterval, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Runtime health evaluation failed");
                try { await Task.Delay(EvaluationInterval, _timeProvider, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            await RefreshExternalStateAsync(cancellationToken);
            PublishSnapshot(_timeProvider.GetLocalNow());
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task RefreshExternalStateAsync(CancellationToken cancellationToken)
    {
        var email = await _configService.LoadEmailAsync(cancellationToken);
        var tms = await _configService.LoadTmsAsync(cancellationToken);
        var alarmCount = 0;
        var criticalAlarmCount = 0;
        var pendingCount = 0;
        DateTimeOffset? oldestPending = null;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MonitorDbContext>();
            var cutoff = _timeProvider.GetLocalNow().AddHours(-24).LocalDateTime;
            alarmCount = await db.AlarmEvents.CountAsync(a => a.OccurredAt >= cutoff, cancellationToken);
            criticalAlarmCount = await db.AlarmEvents.CountAsync(
                a => a.OccurredAt >= cutoff && a.Level == AlarmLevel.Critical, cancellationToken);

            if (tms.IsEnabled)
            {
                pendingCount = await db.MeasurementRecords.CountAsync(r => r.Id > tms.LastPdSyncedId, cancellationToken)
                    + await db.WmMeasurementRecords.CountAsync(r => r.Id > tms.LastWmSyncedId, cancellationToken)
                    + await db.WbaMeasurementRecords.CountAsync(r => r.Id > tms.LastWbaSyncedId, cancellationToken);
                var oldest = await OldestPendingAsync(db, tms, cancellationToken);
                if (oldest.HasValue)
                    oldestPending = new DateTimeOffset(oldest.Value, _timeProvider.LocalTimeZone.GetUtcOffset(oldest.Value));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh runtime health database metrics");
        }

        var (databaseSize, freeDisk) = ReadDiskMetrics();
        lock (_gate)
        {
            _emailConfig = email;
            _tmsConfig = tms;
            _alarmCount24h = alarmCount;
            _criticalAlarmCount24h = criticalAlarmCount;
            _tmsPendingCount = pendingCount;
            _oldestTmsPendingAt = oldestPending;
            _databaseSizeBytes = databaseSize;
            _freeDiskBytes = freeDisk;
            _lastExternalRefresh = _timeProvider.GetLocalNow();
            _externalLoaded = true;
        }
    }

    private static async Task<DateTime?> OldestPendingAsync(MonitorDbContext db, TmsConfig config,
        CancellationToken cancellationToken)
    {
        var candidates = new List<DateTime?>
        {
            await db.MeasurementRecords.Where(r => r.Id > config.LastPdSyncedId).OrderBy(r => r.Timestamp)
                .Select(r => (DateTime?)r.Timestamp).FirstOrDefaultAsync(cancellationToken),
            await db.WmMeasurementRecords.Where(r => r.Id > config.LastWmSyncedId).OrderBy(r => r.Timestamp)
                .Select(r => (DateTime?)r.Timestamp).FirstOrDefaultAsync(cancellationToken),
            await db.WbaMeasurementRecords.Where(r => r.Id > config.LastWbaSyncedId).OrderBy(r => r.Timestamp)
                .Select(r => (DateTime?)r.Timestamp).FirstOrDefaultAsync(cancellationToken)
        };
        return candidates.Where(t => t.HasValue).Min();
    }

    private static (long DatabaseSize, long? FreeDisk) ReadDiskMetrics()
    {
        try
        {
            var dbPath = Path.Combine(AppContext.BaseDirectory, "monitor.db");
            long size = 0;
            foreach (var path in new[] { dbPath, dbPath + "-wal" })
            {
                if (File.Exists(path))
                    size += new FileInfo(path).Length;
            }
            var root = Path.GetPathRoot(AppContext.BaseDirectory);
            long? free = string.IsNullOrWhiteSpace(root) ? null : new DriveInfo(root).AvailableFreeSpace;
            return (size, free);
        }
        catch
        {
            return (0, null);
        }
    }

    private void PublishSnapshot(DateTimeOffset now)
    {
        RuntimeHealthSnapshot snapshot;
        lock (_gate)
        {
            UpdateExpectedIntervals();
            var sources = _sources.Values
                .OrderBy(s => s.Kind)
                .ThenBy(s => s.SourceKey, StringComparer.OrdinalIgnoreCase)
                .Select(s => RuntimeHealthEvaluator.EvaluateSource(s, now, _acquisitionService.IsRunning))
                .ToList();
            var storage = RuntimeHealthEvaluator.EvaluateStorage(_storage.Values, _enabledStorageStreams, now);
            var email = BuildEmailHealth();
            var tms = BuildTmsHealth();
            var candidate = new RuntimeHealthSnapshot
            {
                GeneratedAt = now,
                StartedAt = _currentSnapshot.StartedAt,
                Sources = sources,
                Storage = storage,
                Email = email,
                Tms = tms,
                DataTrustedUntil = RuntimeHealthEvaluator.GetDataTrustedUntil(sources),
                DatabaseSizeBytes = _databaseSizeBytes,
                FreeDiskBytes = _freeDiskBytes,
                TmsPendingCount = _tmsPendingCount,
                OldestTmsPendingAt = _oldestTmsPendingAt,
                AlarmCount24h = _alarmCount24h,
                CriticalAlarmCount24h = _criticalAlarmCount24h,
                DailyHealthEnabled = _emailConfig.DailyHealthEnabled,
                DailyHealthHour = Math.Clamp(_emailConfig.DailyHealthHour, 0, 23),
                LastDailyHealthSuccessAt = _emailConfig.LastDailyHealthSuccessAt
            };
            _currentSnapshot = candidate with { OverallLevel = RuntimeHealthEvaluator.CombineOverall(candidate) };
            snapshot = _currentSnapshot;
        }

        SnapshotChanged.SafeInvoke(snapshot, nameof(SnapshotChanged));
    }

    private ComponentHealthSnapshot BuildEmailHealth()
    {
        var configured = !string.IsNullOrWhiteSpace(_emailConfig.ApiUrl)
            && EmailConfig.SplitRecipients(_emailConfig.Recipients).Count > 0;
        var simulatedBlocked = string.Equals(_driverMode, "Simulated", StringComparison.OrdinalIgnoreCase)
            && !_emailConfig.AllowExternalSendInSimulated;
        var delivery = _emailService.DeliveryStatus;
        var level = !configured || simulatedBlocked
            ? RuntimeHealthLevel.Disabled
            : delivery.LastError != null
                ? RuntimeHealthLevel.Warning
                : delivery.LastAttemptAt.HasValue
                    ? RuntimeHealthLevel.Normal
                    : RuntimeHealthLevel.Unknown;
        return new ComponentHealthSnapshot
        {
            Level = level,
            LastAttemptAt = delivery.LastAttemptAt,
            LastSuccessAt = delivery.LastSuccessAt,
            Error = delivery.LastError
        };
    }

    private ComponentHealthSnapshot BuildTmsHealth()
    {
        var status = _tmsService.SyncStatus;
        var level = !_tmsConfig.IsEnabled
            ? RuntimeHealthLevel.Disabled
            : status.LastError != null
                ? RuntimeHealthLevel.Warning
                : status.LastAttemptAt.HasValue
                    ? RuntimeHealthLevel.Normal
                    : RuntimeHealthLevel.Unknown;
        return new ComponentHealthSnapshot
        {
            Level = level,
            LastAttemptAt = status.LastAttemptAt,
            LastSuccessAt = status.LastSuccessAt,
            Error = status.LastError,
            Summary = status.Summary
        };
    }

    private void UpdateExpectedIntervals()
    {
        var sampling = TimeSpan.FromMilliseconds(Math.Max(100, _acquisitionService.SamplingIntervalMs));
        foreach (var source in _sources.Values)
        {
            var cycles = source.Kind switch
            {
                AcquisitionSourceKind.Wm => Math.Max(1, _acquisitionService.WmSweepEveryN),
                AcquisitionSourceKind.Wba => Math.Max(1, _acquisitionService.WbaSweepEveryN),
                _ => 1
            };
            source.ExpectedInterval = TimeSpan.FromTicks(sampling.Ticks * cycles);
        }

        _storage[StorageStreamKind.Pd].ExpectedInterval =
            TimeSpan.FromTicks(sampling.Ticks * Math.Max(1, _acquisitionService.DbWriteEveryN));
        _storage[StorageStreamKind.Wm].ExpectedInterval =
            TimeSpan.FromTicks(sampling.Ticks * Math.Max(1, _acquisitionService.WmSweepEveryN));
        _storage[StorageStreamKind.Wba].ExpectedInterval =
            TimeSpan.FromTicks(sampling.Ticks * Math.Max(1, _acquisitionService.WbaSweepEveryN));
    }

    private void OnSourceSampleCompleted(AcquisitionSampleResult result)
    {
        var now = _timeProvider.GetLocalNow();
        lock (_gate)
        {
            if (!_sources.TryGetValue(result.SourceKey, out var source))
                return;

            source.LastAttemptAt = now;
            source.LastAttemptFailed = !result.Success;
            source.LastError = result.Success ? null : result.Error;
            if (result.Success)
            {
                source.LastSuccessAt = now;
                source.ConsecutiveFailures = 0;
            }
            else
            {
                source.ConsecutiveFailures++;
            }

            if (result.HasPersistableData)
            {
                var storage = _storage[ToStorageStream(result.Kind)];
                storage.PendingDataSince ??= now;
            }
        }
    }

    private void OnStorageWriteCompleted(StorageWriteResult result)
    {
        var now = _timeProvider.GetLocalNow();
        lock (_gate)
        {
            var storage = _storage[result.Stream];
            storage.LastAttemptAt = now;
            storage.LastAttemptFailed = !result.Success;
            storage.LastError = result.Success ? null : result.Error;
            if (result.Success)
            {
                storage.LastSuccessAt = now;
                storage.PendingDataSince = null;
            }
        }
    }

    private async Task ProcessNotificationsAsync(RuntimeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            await ProcessHealthAlertsAsync(snapshot, cancellationToken);
            await ProcessDailyHealthAsync(snapshot, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Runtime health notification processing failed");
        }
    }

    internal async Task ProcessHealthAlertsAsync(RuntimeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        var issues = snapshot.Sources.Where(s => s.Level == RuntimeHealthLevel.Critical)
            .Select(s => (Key: $"source:{s.SourceKey}", Description: _localization.GetFormat(
                "Health.AlertSourceSilent", s.SourceKey, HealthReportBuilder.Format(s.LastSuccessAt),
                s.SilenceThreshold.TotalSeconds.ToString("F0"))))
            .ToList();
        if (snapshot.Storage.Level == RuntimeHealthLevel.Critical)
        {
            issues.Add(("storage", _localization.GetFormat("Health.AlertStorage",
                snapshot.Storage.Error ?? _localization.GetString("Health.StorageSilent"))));
        }

        var activeKeys = issues.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var staleKey in _nextAlertAttempts.Keys.Where(k => !activeKeys.Contains(k)).ToList())
            _nextAlertAttempts.Remove(staleKey);

        foreach (var issue in issues)
        {
            var now = _timeProvider.GetLocalNow();
            if (_nextAlertAttempts.TryGetValue(issue.Key, out var nextAttempt) && now < nextAttempt)
                continue;

            _nextAlertAttempts[issue.Key] = now + HealthAlertThrottle;
            try
            {
                await _emailService.SendHealthEmailAsync(
                    HealthReportBuilder.BuildAlertSubject(_localization),
                    HealthReportBuilder.BuildAlertBody(_localization, issue.Description, snapshot),
                    cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send runtime health alert for {Issue}", issue.Key);
            }
        }
    }

    internal async Task ProcessDailyHealthAsync(RuntimeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        EmailConfig config;
        lock (_gate) config = _emailConfig;
        if (!config.DailyHealthEnabled)
            return;

        var now = _timeProvider.GetLocalNow();
        var today = now.ToString("yyyy-MM-dd");
        if (now.Hour < Math.Clamp(config.DailyHealthHour, 0, 23)
            || string.Equals(config.LastDailyHealthReportDate, today, StringComparison.Ordinal)
            || now < _nextDailyAttempt)
            return;

        _nextDailyAttempt = now + DailyRetryInterval;
        try
        {
            var sent = await _emailService.SendHealthEmailAsync(
                HealthReportBuilder.BuildDailySubject(_localization, snapshot),
                HealthReportBuilder.BuildDailyBody(_localization, snapshot), cancellationToken);
            if (!sent)
            {
                _nextDailyAttempt = now.AddDays(1);
                _logger.LogInformation("Daily runtime health email skipped by external-send policy; cursor not advanced");
                return;
            }

            var latest = await _configService.LoadEmailAsync(cancellationToken);
            latest.LastDailyHealthReportDate = today;
            latest.LastDailyHealthSuccessAt = now;
            await _configService.SaveEmailAsync(latest, cancellationToken);
            lock (_gate) _emailConfig = latest;
            _logger.LogInformation("Daily runtime health email sent for {Date}", today);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send daily runtime health email; retry will be throttled");
        }
    }

    private static StorageStreamKind ToStorageStream(AcquisitionSourceKind kind) => kind switch
    {
        AcquisitionSourceKind.Pd => StorageStreamKind.Pd,
        AcquisitionSourceKind.Wm => StorageStreamKind.Wm,
        _ => StorageStreamKind.Wba
    };

    public override void Dispose()
    {
        _acquisitionService.SourceSampleCompleted -= OnSourceSampleCompleted;
        _acquisitionService.StorageWriteCompleted -= OnStorageWriteCompleted;
        _refreshGate.Dispose();
        base.Dispose();
    }
}
