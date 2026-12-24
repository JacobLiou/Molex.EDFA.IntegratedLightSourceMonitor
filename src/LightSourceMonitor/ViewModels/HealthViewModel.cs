using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Backup;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Support;
using Microsoft.Extensions.DependencyInjection;

namespace LightSourceMonitor.ViewModels;

public sealed record HealthSourceItemViewModel
{
    public string SourceKey { get; init; } = "";
    public string DeviceSn { get; init; } = "";
    public string KindText { get; init; } = "";
    public RuntimeHealthLevel Level { get; init; }
    public string LevelText { get; init; } = "";
    public string LastAttemptText { get; init; } = "--";
    public string LastSuccessText { get; init; } = "--";
    public string CadenceText { get; init; } = "";
    public string SilenceThresholdText { get; init; } = "";
    public string DetailText { get; init; } = "";
}

public partial class HealthViewModel : ObservableObject, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly IRuntimeHealthService _healthService;
    private readonly IRuntimeJsonConfigService _configService;
    private readonly ILocalizationService _localization;
    private readonly IDatabaseBackupService _backupService;
    private readonly ISupportPackageService _supportPackageService;
    private readonly IBuildInfoService _buildInfoService;
    private bool _disposed;

    [ObservableProperty] private RuntimeHealthSnapshot _snapshot;
    [ObservableProperty] private bool _dailyHealthEnabled;
    [ObservableProperty] private int _dailyHealthHour = 8;
    [ObservableProperty] private bool _isSavingDailyConfig;
    [ObservableProperty] private string _dailyConfigStatus = "";
    [ObservableProperty] private string _refreshStatus = "";
    [ObservableProperty] private string _dataProtectionStatus = "";
    [ObservableProperty] private bool _isDataProtectionBusy;
    [ObservableProperty] private MorningInspectionViewModel? _morningInspection;
    [ObservableProperty] private bool _isMorningInspectionVisible;

    public ObservableCollection<HealthSourceItemViewModel> Sources { get; } = new();

    public HealthViewModel(
        IServiceProvider services,
        IRuntimeHealthService healthService,
        IRuntimeJsonConfigService configService,
        ILocalizationService localization,
        IDatabaseBackupService backupService,
        ISupportPackageService supportPackageService,
        IBuildInfoService buildInfoService)
    {
        _services = services;
        _healthService = healthService;
        _configService = configService;
        _localization = localization;
        _backupService = backupService;
        _supportPackageService = supportPackageService;
        _buildInfoService = buildInfoService;
        _snapshot = healthService.CurrentSnapshot;
        _dailyHealthEnabled = _snapshot.DailyHealthEnabled;
        _dailyHealthHour = _snapshot.DailyHealthHour;
        _healthService.SnapshotChanged += OnHealthSnapshotChanged;
        RefreshSources(_snapshot);
        LoadDailyConfigAsync().SafeFireAndForget("HealthViewModel.LoadDailyConfig");
    }

    public RuntimeHealthLevel OverallLevel => Snapshot.OverallLevel;
    public string OverallText => HealthReportBuilder.LevelText(_localization, Snapshot.OverallLevel);
    public string OverallSummary => _localization.GetString(Snapshot.OverallLevel switch
    {
        RuntimeHealthLevel.Normal => "Health.OverallNormal",
        RuntimeHealthLevel.Warning => "Health.OverallWarning",
        RuntimeHealthLevel.Critical => "Health.OverallCritical",
        RuntimeHealthLevel.Disabled => "Health.LevelDisabled",
        _ => "Health.OverallUnknown"
    });
    public string DataTrustedText => HealthReportBuilder.Format(Snapshot.DataTrustedUntil);
    public string UptimeText => HealthReportBuilder.FormatUptime(Snapshot.Uptime);
    public string GeneratedAtText => HealthReportBuilder.Format(Snapshot.GeneratedAt);
    public string AlarmSummaryText => _localization.GetFormat(
        "Health.Alarms24hValue", Snapshot.AlarmCount24h, Snapshot.CriticalAlarmCount24h);

    public string StorageLevelText => HealthReportBuilder.LevelText(_localization, Snapshot.Storage.Level);
    public string StorageLastAttemptText => HealthReportBuilder.Format(Snapshot.Storage.LastAttemptAt);
    public string StorageLastSuccessText => HealthReportBuilder.Format(Snapshot.Storage.LastSuccessAt);
    public string StorageErrorText => string.IsNullOrWhiteSpace(Snapshot.Storage.Error)
        ? _localization.GetString("Health.NoRecentError") : Snapshot.Storage.Error;
    public string DatabaseSizeText => FormatBytes(Snapshot.DatabaseSizeBytes);
    public string FreeDiskText => Snapshot.FreeDiskBytes.HasValue
        ? FormatBytes(Snapshot.FreeDiskBytes.Value) : "--";

    public string EmailLevelText => HealthReportBuilder.LevelText(_localization, Snapshot.Email.Level);
    public string EmailLastAttemptText => HealthReportBuilder.Format(Snapshot.Email.LastAttemptAt);
    public string EmailLastSuccessText => HealthReportBuilder.Format(Snapshot.Email.LastSuccessAt);
    public string EmailErrorText => string.IsNullOrWhiteSpace(Snapshot.Email.Error)
        ? _localization.GetString("Health.NoRecentError") : Snapshot.Email.Error;

    public string TmsLevelText => HealthReportBuilder.LevelText(_localization, Snapshot.Tms.Level);
    public string TmsSummaryText => string.IsNullOrWhiteSpace(Snapshot.Tms.Summary)
        ? _localization.GetString("Common.NotRun") : Snapshot.Tms.Summary;
    public string TmsLastSuccessText => HealthReportBuilder.Format(Snapshot.Tms.LastSuccessAt);
    public string TmsPendingText => Snapshot.TmsPendingCount.ToString("N0");
    public string TmsOldestPendingText => HealthReportBuilder.Format(Snapshot.OldestTmsPendingAt);

    public string DailyHealthScheduleText => Snapshot.DailyHealthEnabled
        ? _localization.GetFormat("Health.DailyEnabledAt", Snapshot.DailyHealthHour)
        : _localization.GetString("Health.DailyDisabled");
    public string LastDailyHealthText => HealthReportBuilder.Format(Snapshot.LastDailyHealthSuccessAt);

    public DatabaseBackupSnapshot Backup => _backupService.Status;
    public RuntimeHealthLevel BackupLevel => Backup.State switch
    {
        DatabaseBackupState.Success => RuntimeHealthLevel.Normal,
        DatabaseBackupState.Failed => RuntimeHealthLevel.Warning,
        _ => RuntimeHealthLevel.Unknown
    };
    public string BackupLevelText => HealthReportBuilder.LevelText(_localization, BackupLevel);
    public string BackupLastSuccessText => HealthReportBuilder.Format(Backup.LastSuccessAt);
    public string BackupFileText => string.IsNullOrWhiteSpace(Backup.LastBackupFileName) ? "--" : Backup.LastBackupFileName;
    public string BackupRetentionText => _localization.GetFormat("Health.BackupRetentionValue", Backup.RetainedFileCount);
    public string BackupErrorText => string.IsNullOrWhiteSpace(Backup.LastError)
        ? _localization.GetString("Health.NoRecentError") : Backup.LastError;
    public BuildInfoSnapshot BuildInfo => _buildInfoService.Current;
    public string BuildVersionText => $"v{BuildInfo.Version}";
    public string BuildInformationalText => BuildInfo.InformationalVersion;
    public string BuildCommitText => BuildInfo.Commit;
    public string BuildTimeText => BuildInfo.BuildTimeUtc == DateTimeOffset.MinValue
        ? "--" : BuildInfo.BuildTimeUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
    public string ConfigVersionText => _localization.GetFormat(
        "Health.ConfigVersionValue", BuildInfo.TopologyConfigVersion, BuildInfo.ConfigFingerprint);

    partial void OnSnapshotChanged(RuntimeHealthSnapshot value) => OnPropertyChanged(string.Empty);

    private void OnHealthSnapshotChanged(RuntimeHealthSnapshot snapshot) =>
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            if (_disposed) return;
            Snapshot = snapshot;
            RefreshSources(snapshot);
        });

    private void RefreshSources(RuntimeHealthSnapshot snapshot)
    {
        Sources.Clear();
        foreach (var source in snapshot.Sources)
        {
            Sources.Add(new HealthSourceItemViewModel
            {
                SourceKey = source.SourceKey,
                DeviceSn = source.DeviceSn,
                KindText = HealthReportBuilder.SourceKindText(_localization, source.Kind),
                Level = source.Level,
                LevelText = HealthReportBuilder.LevelText(_localization, source.Level),
                LastAttemptText = HealthReportBuilder.Format(source.LastAttemptAt),
                LastSuccessText = HealthReportBuilder.Format(source.LastSuccessAt),
                CadenceText = _localization.GetFormat("Health.CadenceValue", source.ExpectedInterval.TotalSeconds.ToString("F0")),
                SilenceThresholdText = _localization.GetFormat("Health.SilenceThresholdValue", source.SilenceThreshold.TotalSeconds.ToString("F0")),
                DetailText = BuildSourceDetail(source)
            });
        }
    }

    private string BuildSourceDetail(SourceHealthSnapshot source)
    {
        if (source.IsSilent)
        {
            var since = source.LastSuccessAt ?? Snapshot.StartedAt;
            return _localization.GetFormat("Health.SourceSilentDetail",
                (Snapshot.GeneratedAt - since).TotalSeconds.ToString("F0"));
        }
        if (source.Level == RuntimeHealthLevel.Unknown)
            return _localization.GetString("Health.SourceWaiting");
        if (source.ConsecutiveFailures > 0)
        {
            var failure = _localization.GetFormat("Health.SourceFailures", source.ConsecutiveFailures);
            return string.IsNullOrWhiteSpace(source.Error) ? failure : $"{failure} · {source.Error}";
        }
        return _localization.GetString("Health.SourceFresh");
    }

    private async Task LoadDailyConfigAsync()
    {
        var config = await _configService.LoadEmailAsync();
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            DailyHealthEnabled = config.DailyHealthEnabled;
            DailyHealthHour = Math.Clamp(config.DailyHealthHour, 0, 23);
        });
    }

    [RelayCommand]
    private async Task Refresh()
    {
        try
        {
            await _healthService.RefreshAsync();
            RefreshStatus = _localization.GetString("Health.Refreshed");
        }
        catch (Exception ex)
        {
            RefreshStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ShowMorningInspection()
    {
        MorningInspection ??= _services.GetRequiredService<MorningInspectionViewModel>();
        IsMorningInspectionVisible = true;
        await MorningInspection.GenerateCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void CloseMorningInspection()
    {
        IsMorningInspectionVisible = false;
        MorningInspection = null;
    }

    [RelayCommand]
    private async Task SaveDailyHealthConfig()
    {
        if (IsSavingDailyConfig) return;
        IsSavingDailyConfig = true;
        try
        {
            var config = await _configService.LoadEmailAsync();
            if (DailyHealthEnabled && (string.IsNullOrWhiteSpace(config.ApiUrl)
                || EmailConfig.SplitRecipients(config.Recipients).Count == 0))
            {
                DailyConfigStatus = _localization.GetString("Health.DailyNeedEmail");
                return;
            }

            config.DailyHealthEnabled = DailyHealthEnabled;
            config.DailyHealthHour = Math.Clamp(DailyHealthHour, 0, 23);
            await _configService.SaveEmailAsync(config);
            await _healthService.RefreshAsync();
            DailyConfigStatus = _localization.GetString("Health.DailyConfigSaved");
        }
        catch (Exception ex)
        {
            DailyConfigStatus = _localization.GetFormat("Common.SaveFailed", ex.Message);
        }
        finally
        {
            IsSavingDailyConfig = false;
        }
    }

    [RelayCommand]
    private async Task BackupNow()
    {
        if (IsDataProtectionBusy) return;
        IsDataProtectionBusy = true;
        try
        {
            var result = await _backupService.BackupNowAsync();
            DataProtectionStatus = result.State == DatabaseBackupState.Success
                ? _localization.GetFormat("Health.BackupSucceeded", result.LastBackupFileName)
                : _localization.GetFormat("Health.BackupFailed", result.LastError);
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            DataProtectionStatus = _localization.GetFormat("Health.BackupFailed", ex.Message);
        }
        finally
        {
            IsDataProtectionBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportSupportPackage()
    {
        if (IsDataProtectionBusy) return;
        IsDataProtectionBusy = true;
        try
        {
            var result = await _supportPackageService.ExportAsync();
            DataProtectionStatus = _localization.GetFormat(
                "Health.SupportExported", result.PackagePath, result.EntryCount);
            if (result.Warnings.Count > 0)
                DataProtectionStatus += _localization.GetFormat("Health.SupportWarnings", result.Warnings.Count);
        }
        catch (Exception ex)
        {
            DataProtectionStatus = _localization.GetFormat("Health.SupportExportFailed", ex.Message);
        }
        finally
        {
            IsDataProtectionBusy = false;
        }
    }

    private static string FormatBytes(long bytes)
    {
        const double kb = 1024;
        const double mb = kb * 1024;
        const double gb = mb * 1024;
        return bytes >= gb ? $"{bytes / gb:F2} GB"
            : bytes >= mb ? $"{bytes / mb:F2} MB"
            : bytes >= kb ? $"{bytes / kb:F1} KB"
            : $"{bytes} B";
    }

    public void Dispose()
    {
        _disposed = true;
        _healthService.SnapshotChanged -= OnHealthSnapshotChanged;
    }
}
