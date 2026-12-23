using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LightSourceMonitor.Drivers;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Diagnostics;
using LightSourceMonitor.Services.Email;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Runtime;
using LightSourceMonitor.Services.Tms;
using HandyControl.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LightSourceMonitor.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private const int MinSamplingIntervalMs = 100;
    private const int MinCycleEveryN = 1;

    private readonly IServiceProvider _services;
    private readonly IEmailService _emailService;
    private readonly ITmsService _tmsService;
    private readonly IChannelCatalog _channelCatalog;
    private readonly IPdDriverManager _pdDriverManager;
    private readonly IWbaDeviceManager _wbaDeviceManager;
    private readonly DriverSettings _driverSettings;
    private readonly WavelengthServiceSettings _wmServiceSettings;
    private readonly IRuntimeJsonConfigService _runtimeJsonConfig;
    private readonly IDeviceDiagnosticsService _diagnosticsService;
    private readonly IAutoStartService _autoStartService;
    private readonly ILocalizationService _localization;
    private readonly ILogger<SettingsViewModel> _logger;

    [ObservableProperty] private string _emailApiUrl = "";
    [ObservableProperty] private bool _canAddRecipient = true;

    [ObservableProperty] private double _wmAlarmDelta = 0.05;

    [ObservableProperty] private string _tmsBaseUrl = "";
    [ObservableProperty] private string _tmsApiKey = "";
    [ObservableProperty] private int _tmsUploadIntervalSec = 300;
    [ObservableProperty] private string _tmsSyncStatus = "";

    [ObservableProperty] private int _samplingIntervalMs = 5000;
    [ObservableProperty] private int _wmSweepEveryN = 36;
    [ObservableProperty] private int _wbaSweepEveryN = 1;
    [ObservableProperty] private int _dbWriteEveryN = 10;

    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _acqParamsStatus = "";
    [ObservableProperty] private string _driverMode = "";
    [ObservableProperty] private string _pdDriverStatus = "";
    [ObservableProperty] private string _wbaDriverStatus = "";
    [ObservableProperty] private string _wmDriverStatus = "";
    [ObservableProperty] private bool _isAcquisitionRunning;
    [ObservableProperty] private string _wmConfigXmlPath = "";
    [ObservableProperty] private string _wmServiceMode = "";
    [ObservableProperty] private string _wmComPort = "";
    [ObservableProperty] private int _wmComBaudRate;
    [ObservableProperty] private int _wmTableChannelCount;
    [ObservableProperty] private string _wmQueryDeviceId = "";
    [ObservableProperty] private bool _wmServiceIsSimulated;
    [ObservableProperty] private string _emailTestStatusIcon = "";
    [ObservableProperty] private string _emailTestStatusColor = "#9898B0";
    [ObservableProperty] private string _emailTestStatusText = "";

    [ObservableProperty] private bool _isDiagnosticsRunning;
    [ObservableProperty] private string _diagnosticsSummary = "";
    [ObservableProperty] private bool _hasDiagnosticsResults;
    [ObservableProperty] private string _configSnippet = "";

    [ObservableProperty] private bool _autoStartEnabled;
    [ObservableProperty] private string _autoStartStatus = "";
    [ObservableProperty] private string _watchdogStatus = "";
    [ObservableProperty] private LanguageOption? _selectedLanguage;

    private bool _suppressAutoStartToggle;

    private int _consecutiveEmailFailureCount;

    public ObservableCollection<LaserChannel> Channels { get; } = new();
    public ObservableCollection<EmailRecipientItem> Recipients { get; } = new();
    public ObservableCollection<WbaDeviceSettings> WbaDevices { get; } = new();
    public ObservableCollection<WavelengthServiceChannelSpec> WmServiceChannelSpecs { get; } = new();
    public ObservableCollection<DeviceDiagnosticResult> DiagnosticsResults { get; } = new();
    public ObservableCollection<DiscoveredDevice> DiscoveredDevices { get; } = new();

    /// <summary>受支持语言列表（供语言下拉），显示名以各自语言书写。</summary>
    public IReadOnlyList<LanguageOption> LanguageOptions => _localization.SupportedLanguages;

    public SettingsViewModel(IServiceProvider services, IEmailService emailService,
                             ITmsService tmsService, IChannelCatalog channelCatalog, IPdDriverManager pdDriverManager,
                             IWbaDeviceManager wbaDeviceManager,
                             IOptions<DriverSettings> driverOptions,
                             IOptions<WavelengthServiceSettings> wmServiceOptions,
                             IRuntimeJsonConfigService runtimeJsonConfig,
                             IDeviceDiagnosticsService diagnosticsService,
                             IAutoStartService autoStartService,
                             ILocalizationService localization,
                             ILogger<SettingsViewModel> logger)
    {
        _services = services;
        _emailService = emailService;
        _tmsService = tmsService;
        _channelCatalog = channelCatalog;
        _pdDriverManager = pdDriverManager;
        _wbaDeviceManager = wbaDeviceManager;
        _driverSettings = driverOptions.Value;
        _wmServiceSettings = wmServiceOptions.Value;
        _runtimeJsonConfig = runtimeJsonConfig;
        _diagnosticsService = diagnosticsService;
        _autoStartService = autoStartService;
        _localization = localization;
        _logger = logger;

        TmsSyncStatus = L10n.Get("Common.NotRun");
        DiagnosticsSummary = L10n.Get("Common.NotRun");
        WatchdogStatus = L10n.Get("Settings.WatchdogNotRunning");

        Recipients.CollectionChanged += (_, _) =>
            CanAddRecipient = Recipients.Count < EmailConfig.MaxRecipientCount;
        LoadSettingsAsync().SafeFireAndForget("SettingsViewModel.LoadSettings");
    }

    /// <summary>语言切换：即时生效（LocalizationService 热替换词典 + MainViewModel 重建页面），并持久化。</summary>
    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (value == null || string.Equals(value.Code, _localization.CurrentLanguage, StringComparison.OrdinalIgnoreCase))
            return;
        _localization.SetLanguage(value.Code);
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            var email = await _runtimeJsonConfig.LoadEmailAsync();
            EmailApiUrl = email.ApiUrl;
            LoadRecipientList(email.Recipients);

            var tms = await _runtimeJsonConfig.LoadTmsAsync();
            TmsBaseUrl = tms.BaseUrl;
            TmsApiKey = tms.ApiKey;
            TmsUploadIntervalSec = tms.UploadIntervalSec;
            TmsSyncStatus = _tmsService.SyncStatusSummary;

            SelectedLanguage = LanguageOptions.FirstOrDefault(l =>
                string.Equals(l.Code, _localization.CurrentLanguage, StringComparison.OrdinalIgnoreCase));

            var acqConfig = await _runtimeJsonConfig.LoadAcquisitionAsync();
            SamplingIntervalMs = acqConfig.SamplingIntervalMs;
            WmSweepEveryN = acqConfig.WmSweepEveryN;
            WbaSweepEveryN = acqConfig.WbaSweepEveryN > 0 ? acqConfig.WbaSweepEveryN : 1;
            DbWriteEveryN = acqConfig.DbWriteEveryN;

            var channels = _channelCatalog.GetAllChannels()
                .OrderBy(c => c.DeviceSN, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.ChannelIndex)
                .ToList();
            Channels.Clear();
            foreach (var ch in channels) Channels.Add(ch);

            WbaDevices.Clear();
            foreach (var wba in _driverSettings.WbaDevices)
                WbaDevices.Add(wba);

            var wmDriver = _services.GetRequiredService<IWavelengthMeterDriver>();
            DriverMode = string.Equals(_driverSettings.Mode, "Simulated", StringComparison.OrdinalIgnoreCase)
                ? "Simulated"
                : "Hardware";

            WmConfigXmlPath = string.IsNullOrWhiteSpace(_driverSettings.WmConfigXmlPath)
                ? L10n.Get("Settings.NotConfigured")
                : _driverSettings.WmConfigXmlPath;
            WmServiceMode = string.IsNullOrWhiteSpace(_wmServiceSettings.Mode)
                ? "Socket"
                : _wmServiceSettings.Mode;
            WmComPort = _wmServiceSettings.ComPort;
            WmComBaudRate = _wmServiceSettings.BaudRate;
            WmTableChannelCount = _wmServiceSettings.TableChannelCount;
            WmQueryDeviceId = string.IsNullOrWhiteSpace(_wmServiceSettings.QueryDeviceId)
                ? L10n.Get("Settings.AutoFirstDevice")
                : _wmServiceSettings.QueryDeviceId;
            WmServiceIsSimulated = _wmServiceSettings.IsSimulated;
            WmAlarmDelta = _wmServiceSettings.DefaultWavelengthAlarmDeltaNm;

            WmServiceChannelSpecs.Clear();
            foreach (var spec in _wmServiceSettings.ChannelSpecs ?? [])
                WmServiceChannelSpecs.Add(spec);

            var states = _pdDriverManager.ConnectionStates;
            int connectedCount = states.Count(kvp => kvp.Value);
            PdDriverStatus = states.Count == 0
                ? L10n.Get("Settings.NoPdDevices")
                : L10n.GetFormat("Settings.ConnectedCount", connectedCount, states.Count);

            var wbaStates = _wbaDeviceManager.ConnectionStates;
            int wbaConnectedCount = wbaStates.Count(kvp => kvp.Value);
            WbaDriverStatus = wbaStates.Count == 0
                ? L10n.Get("Settings.NoWbaDevices")
                : L10n.GetFormat("Settings.ConnectedCount", wbaConnectedCount, wbaStates.Count);

            WmDriverStatus = wmDriver.IsInitialized
                ? L10n.Get("Settings.Initialized")
                : L10n.Get("Settings.NotInitialized");

            var acq = _services.GetRequiredService<IAcquisitionService>();
            IsAcquisitionRunning = acq.IsRunning;
            SamplingIntervalMs = acq.SamplingIntervalMs;
            WmSweepEveryN = acq.WmSweepEveryN;
            WbaSweepEveryN = acq.WbaSweepEveryN > 0 ? acq.WbaSweepEveryN : 1;
            DbWriteEveryN = acq.DbWriteEveryN;

            _suppressAutoStartToggle = true;
            AutoStartEnabled = _autoStartService.IsAutoStartEnabled();
            _suppressAutoStartToggle = false;
            RefreshWatchdogStatus();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load settings");
        }
    }

    [RelayCommand]
    private async Task SaveSettings()
    {
        try
        {
            var email = await _runtimeJsonConfig.LoadEmailAsync();
            email.ApiUrl = EmailApiUrl.Trim();
            email.Recipients = string.Join(";", GetRecipientAddresses());
            await _runtimeJsonConfig.SaveEmailAsync(email);

            var tms = await _runtimeJsonConfig.LoadTmsAsync();
            tms.BaseUrl = TmsBaseUrl.Trim();
            tms.ApiKey = TmsApiKey.Trim();
            tms.UploadIntervalSec = TmsUploadIntervalSec;
            tms.IsEnabled = !string.IsNullOrWhiteSpace(TmsBaseUrl);
            await _runtimeJsonConfig.SaveTmsAsync(tms);

            StatusMessage = L10n.Get("Settings.Saved");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings");
            StatusMessage = L10n.GetFormat("Common.SaveFailed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveEmailSettings()
    {
        if (!ValidateEmailConfig(out var error))
        {
            EmailTestStatusIcon = "✖";
            EmailTestStatusColor = "#FF1744";
            EmailTestStatusText = error;
            StatusMessage = error;
            return;
        }

        try
        {
            await PersistEmailSettingsAsync();
            EmailTestStatusIcon = "✔";
            EmailTestStatusColor = "#00E676";
            EmailTestStatusText = L10n.Get("Settings.EmailSaved");
            StatusMessage = L10n.Get("Settings.EmailSaved");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save email settings");
            EmailTestStatusIcon = "✖";
            EmailTestStatusColor = "#FF1744";
            EmailTestStatusText = L10n.Get("Settings.EmailSaveFailed");
            StatusMessage = L10n.GetFormat("Settings.EmailSaveFailedWith", ex.Message);
        }
    }

    [RelayCommand]
    private async Task TestEmailApi()
    {
        try
        {
            if (!ValidateEmailConfig(out var error))
            {
                EmailTestStatusIcon = "✖";
                EmailTestStatusColor = "#FF1744";
                EmailTestStatusText = error;
                StatusMessage = error;
                return;
            }

            await PersistEmailSettingsAsync();

            StatusMessage = L10n.Get("Settings.CallingEmailApi");
            var sent = await _emailService.SendTestEmailAsync();
            if (!sent)
            {
                EmailTestStatusIcon = "–";
                EmailTestStatusColor = "#FFAB00";
                EmailTestStatusText = L10n.Get("Settings.EmailSendSkipped");
                StatusMessage = EmailTestStatusText;
                return;
            }
            _consecutiveEmailFailureCount = 0;
            EmailTestStatusIcon = "✔";
            EmailTestStatusColor = "#00E676";
            EmailTestStatusText = L10n.Get("Settings.TestRequestSent");
            StatusMessage = L10n.Get("Settings.TestEmailSent");
        }
        catch (Exception ex)
        {
            _consecutiveEmailFailureCount++;
            EmailTestStatusIcon = "✖";
            EmailTestStatusColor = "#FF1744";
            EmailTestStatusText = L10n.Get("Settings.TestEmailFailed");
            StatusMessage = L10n.GetFormat("Common.SendFailed", ex.Message);

            if (_consecutiveEmailFailureCount >= 3)
            {
                Growl.WarningGlobal(L10n.Get("Settings.EmailFailGrowl"));
            }
        }
    }

    // ── 邮件收件人（最多 8 个，逐行输入，存储串以 ';' 分隔）──────────

    [RelayCommand]
    private void AddRecipient()
    {
        if (Recipients.Count >= EmailConfig.MaxRecipientCount)
            return;
        Recipients.Add(new EmailRecipientItem());
    }

    [RelayCommand]
    private void RemoveRecipient(EmailRecipientItem? item)
    {
        if (item == null)
            return;
        Recipients.Remove(item);
        if (Recipients.Count == 0)
            Recipients.Add(new EmailRecipientItem());
    }

    private void LoadRecipientList(string stored)
    {
        var addresses = EmailConfig.SplitRecipients(stored);
        Recipients.Clear();
        if (addresses.Count == 0)
            addresses.Add("");
        foreach (var address in addresses)
            Recipients.Add(new EmailRecipientItem { Address = address });
    }

    private List<string> GetRecipientAddresses() =>
        EmailConfig.SplitRecipients(string.Join(";", Recipients.Select(r => r.Address)));

    private async Task PersistEmailSettingsAsync()
    {
        var email = await _runtimeJsonConfig.LoadEmailAsync();
        email.ApiUrl = EmailApiUrl.Trim();
        email.Recipients = string.Join(";", GetRecipientAddresses());
        await _runtimeJsonConfig.SaveEmailAsync(email);
    }

    private bool ValidateEmailConfig(out string error)
    {
        if (string.IsNullOrWhiteSpace(EmailApiUrl))
        {
            error = L10n.Get("Settings.ErrEmailUrlRequired");
            return false;
        }

        if (!Uri.TryCreate(EmailApiUrl, UriKind.Absolute, out var apiUri)
            || (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps))
        {
            error = L10n.Get("Settings.ErrEmailUrlInvalid");
            return false;
        }

        var addressCount = GetRecipientAddresses().Count;
        if (addressCount == 0)
        {
            error = L10n.Get("Settings.ErrRecipientRequired");
            return false;
        }

        if (addressCount > EmailConfig.MaxRecipientCount)
        {
            error = L10n.GetFormat("Settings.ErrRecipientMax", EmailConfig.MaxRecipientCount);
            return false;
        }

        error = string.Empty;
        return true;
    }

    [RelayCommand]
    private async Task TestTmsConnection()
    {
        try
        {
            StatusMessage = L10n.Get("Settings.TestingTms");
            var ok = await _tmsService.TestConnectionAsync();
            StatusMessage = L10n.Get(ok ? "Settings.TmsOk" : "Settings.TmsFail");
            TmsSyncStatus = _tmsService.SyncStatusSummary;
        }
        catch (Exception ex)
        {
            StatusMessage = L10n.GetFormat("Common.ConnectFailed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveTmsSettings()
    {
        try
        {
            var tms = await _runtimeJsonConfig.LoadTmsAsync();
            tms.BaseUrl = TmsBaseUrl.Trim();
            tms.ApiKey = TmsApiKey.Trim();
            tms.UploadIntervalSec = TmsUploadIntervalSec;
            tms.IsEnabled = !string.IsNullOrWhiteSpace(TmsBaseUrl);
            await _runtimeJsonConfig.SaveTmsAsync(tms);
            StatusMessage = L10n.Get("Settings.TmsSaved");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save TMS settings");
            StatusMessage = L10n.GetFormat("Settings.TmsSaveFailed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ApplyAcquisitionParams()
    {
        try
        {
            var acq = _services.GetRequiredService<IAcquisitionService>();

            // Prevent invalid values from breaking acquisition loop modulo operations.
            SamplingIntervalMs = Math.Max(MinSamplingIntervalMs, SamplingIntervalMs);
            WmSweepEveryN = Math.Max(MinCycleEveryN, WmSweepEveryN);
            WbaSweepEveryN = Math.Max(MinCycleEveryN, WbaSweepEveryN);
            DbWriteEveryN = Math.Max(MinCycleEveryN, DbWriteEveryN);

            acq.SamplingIntervalMs = SamplingIntervalMs;
            acq.WmSweepEveryN = WmSweepEveryN;
            acq.WbaSweepEveryN = WbaSweepEveryN;
            acq.DbWriteEveryN = DbWriteEveryN;
            AcqParamsStatus = L10n.GetFormat("Settings.AcqApplied", SamplingIntervalMs, WmSweepEveryN, WbaSweepEveryN, DbWriteEveryN);
            _logger.LogInformation(
                "Acquisition params updated: interval={Interval}ms, wmEvery={WmN}, wbaEvery={WbaN}, dbEvery={DbN}",
                SamplingIntervalMs, WmSweepEveryN, WbaSweepEveryN, DbWriteEveryN);

            await _runtimeJsonConfig.SaveAcquisitionAsync(new AcquisitionConfig
            {
                SamplingIntervalMs = SamplingIntervalMs,
                WmSweepEveryN = WmSweepEveryN,
                WbaSweepEveryN = WbaSweepEveryN,
                DbWriteEveryN = DbWriteEveryN
            });
        }
        catch (Exception ex)
        {
            AcqParamsStatus = L10n.GetFormat("Common.ApplyFailed", ex.Message);
            _logger.LogError(ex, "Failed to apply acquisition params");
        }
    }

    // ── 开机自启 / 看门狗守护 ───────────────────────────────────────

    partial void OnAutoStartEnabledChanged(bool value)
    {
        if (_suppressAutoStartToggle)
            return;

        bool ok;
        string message;
        if (value)
            ok = _autoStartService.TryEnable(out message);
        else
            ok = _autoStartService.TryDisable(out message);

        AutoStartStatus = message;
        RefreshWatchdogStatus();

        if (ok)
        {
            _logger.LogInformation("Autostart toggled: {Message}", message);
        }
        else
        {
            _logger.LogError("Autostart toggle failed: {Message}", message);
            Growl.ErrorGlobal(message);
            RevertAutoStartToggle();
        }
    }

    /// <summary>开关回弹（失败时恢复 UI 状态，不再次触发切换逻辑）。</summary>
    private void RevertAutoStartToggle()
    {
        _suppressAutoStartToggle = true;
        AutoStartEnabled = !AutoStartEnabled;
        _suppressAutoStartToggle = false;
    }

    private void RefreshWatchdogStatus()
    {
        WatchdogStatus = L10n.Get(_autoStartService.IsWatchdogRunning()
            ? "Settings.WatchdogRunning"
            : "Settings.WatchdogNotRunning");
    }

    // ── 设备诊断 ─────────────────────────────────────────────────────

    [RelayCommand]
    private async Task RunDiagnostics()
    {
        if (IsDiagnosticsRunning) return;
        IsDiagnosticsRunning = true;
        StatusMessage = L10n.Get("Settings.DiagRunning");

        try
        {
            var report = await _diagnosticsService.RunDiagnosticsAsync();

            DiagnosticsResults.Clear();
            foreach (var result in report.Results)
                DiagnosticsResults.Add(result);

            HasDiagnosticsResults = DiagnosticsResults.Count > 0;
            DiagnosticsSummary = report.SummaryText;
            StatusMessage = report.SummaryText;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Device diagnostics failed");
            StatusMessage = L10n.GetFormat("Settings.DiagFailed", ex.Message);
        }
        finally
        {
            IsDiagnosticsRunning = false;
            var acq = _services.GetRequiredService<IAcquisitionService>();
            IsAcquisitionRunning = acq.IsRunning;
        }
    }

    [RelayCommand]
    private async Task ScanDevices()
    {
        try
        {
            var devices = await _diagnosticsService.DiscoverDevicesAsync();
            DiscoveredDevices.Clear();
            foreach (var device in devices)
                DiscoveredDevices.Add(device);

            var pdCount = devices.Count(d => d.Kind == DiscoveredDeviceKind.PdUsb);
            var wbaCount = devices.Count(d => d.IsWba);
            var comCount = devices.Count(d => d.Kind == DiscoveredDeviceKind.ComPort);
            StatusMessage = L10n.GetFormat("Settings.ScanDone", pdCount, wbaCount, comCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Device scan failed");
            StatusMessage = L10n.GetFormat("Settings.ScanFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void GenerateConfigSnippet()
    {
        ConfigSnippet = _diagnosticsService.BuildDriverConfigSnippet(DiscoveredDevices.Where(d => d.IsSelected));

        if (string.IsNullOrEmpty(ConfigSnippet))
        {
            StatusMessage = L10n.Get("Settings.NoDevicesFound");
            return;
        }

        StatusMessage = L10n.Get("Settings.SnippetGenerated");
    }

    [RelayCommand]
    private void CopyConfigSnippet()
    {
        if (string.IsNullOrWhiteSpace(ConfigSnippet)) return;
        Clipboard.SetText(ConfigSnippet);
        StatusMessage = L10n.Get("Settings.SnippetCopied");
    }

    [RelayCommand]
    private void ApplyDiscoveredConfig()
    {
        try
        {
            if (!_diagnosticsService.TryApplyDriverConfig(ConfigSnippet, out var error))
            {
                StatusMessage = L10n.GetFormat("Common.ApplyFailed", error);
                return;
            }

            var choice = System.Windows.MessageBox.Show(
                L10n.Get("Settings.ApplyRestartText"),
                L10n.Get("Settings.ApplyRestartTitle"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.OK)
            {
                RestartApplication();
                return;
            }

            StatusMessage = L10n.Get("Settings.ConfigWritten");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Apply discovered config failed");
            StatusMessage = L10n.GetFormat("Common.ApplyFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void UndoGeneratedConfig()
    {
        try
        {
            if (!_diagnosticsService.TryRemoveGeneratedConfig(out var message))
            {
                StatusMessage = message;
                return;
            }

            var choice = System.Windows.MessageBox.Show(
                L10n.GetFormat("Settings.UndoRestartText", message),
                L10n.Get("Settings.UndoTitle"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.OK)
            {
                RestartApplication();
                return;
            }

            StatusMessage = L10n.GetFormat("Settings.RestartPending", message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Undo wizard config failed");
            StatusMessage = L10n.GetFormat("Settings.UndoFailed", ex.Message);
        }
    }

    private static void RestartApplication()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                // 单实例交接：新实例等待旧实例释放 Mutex（≤15s）后接管，避免双开竞态
                Arguments = "--handoff"
            });
        System.Windows.Application.Current.Shutdown(0);
    }
}
