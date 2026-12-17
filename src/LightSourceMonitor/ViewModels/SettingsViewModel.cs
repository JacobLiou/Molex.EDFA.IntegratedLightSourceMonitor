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
    private readonly ILogger<SettingsViewModel> _logger;

    [ObservableProperty] private string _emailApiUrl = "";
    [ObservableProperty] private bool _canAddRecipient = true;

    [ObservableProperty] private double _wmAlarmDelta = 0.05;

    [ObservableProperty] private string _tmsBaseUrl = "";
    [ObservableProperty] private string _tmsApiKey = "";
    [ObservableProperty] private int _tmsUploadIntervalSec = 300;
    [ObservableProperty] private string _tmsSyncStatus = "尚未运行";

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
    [ObservableProperty] private string _diagnosticsSummary = "尚未运行";
    [ObservableProperty] private bool _hasDiagnosticsResults;
    [ObservableProperty] private string _configSnippet = "";

    [ObservableProperty] private bool _autoStartEnabled;
    [ObservableProperty] private string _autoStartStatus = "";
    [ObservableProperty] private string _watchdogStatus = "看门狗：未运行";

    private bool _suppressAutoStartToggle;

    private int _consecutiveEmailFailureCount;

    public ObservableCollection<LaserChannel> Channels { get; } = new();
    public ObservableCollection<EmailRecipientItem> Recipients { get; } = new();
    public ObservableCollection<WbaDeviceSettings> WbaDevices { get; } = new();
    public ObservableCollection<WavelengthServiceChannelSpec> WmServiceChannelSpecs { get; } = new();
    public ObservableCollection<DeviceDiagnosticResult> DiagnosticsResults { get; } = new();
    public ObservableCollection<DiscoveredDevice> DiscoveredDevices { get; } = new();

    public SettingsViewModel(IServiceProvider services, IEmailService emailService,
                             ITmsService tmsService, IChannelCatalog channelCatalog, IPdDriverManager pdDriverManager,
                             IWbaDeviceManager wbaDeviceManager,
                             IOptions<DriverSettings> driverOptions,
                             IOptions<WavelengthServiceSettings> wmServiceOptions,
                             IRuntimeJsonConfigService runtimeJsonConfig,
                             IDeviceDiagnosticsService diagnosticsService,
                             IAutoStartService autoStartService,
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
        _logger = logger;
        Recipients.CollectionChanged += (_, _) =>
            CanAddRecipient = Recipients.Count < EmailConfig.MaxRecipientCount;
        LoadSettingsAsync().SafeFireAndForget("SettingsViewModel.LoadSettings");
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
                ? "模拟模式 (Simulated)"
                : "硬件模式 (Hardware)";

            WmConfigXmlPath = string.IsNullOrWhiteSpace(_driverSettings.WmConfigXmlPath)
                ? "(未配置)"
                : _driverSettings.WmConfigXmlPath;
            WmServiceMode = string.IsNullOrWhiteSpace(_wmServiceSettings.Mode)
                ? "Socket"
                : _wmServiceSettings.Mode;
            WmComPort = _wmServiceSettings.ComPort;
            WmComBaudRate = _wmServiceSettings.BaudRate;
            WmTableChannelCount = _wmServiceSettings.TableChannelCount;
            WmQueryDeviceId = string.IsNullOrWhiteSpace(_wmServiceSettings.QueryDeviceId)
                ? "(自动使用首个设备)"
                : _wmServiceSettings.QueryDeviceId;
            WmServiceIsSimulated = _wmServiceSettings.IsSimulated;
            WmAlarmDelta = _wmServiceSettings.DefaultWavelengthAlarmDeltaNm;

            WmServiceChannelSpecs.Clear();
            foreach (var spec in _wmServiceSettings.ChannelSpecs ?? [])
                WmServiceChannelSpecs.Add(spec);

            var states = _pdDriverManager.ConnectionStates;
            int connectedCount = states.Count(kvp => kvp.Value);
            PdDriverStatus = states.Count == 0
                ? "未配置PD设备"
                : $"{connectedCount}/{states.Count} 已连接";

            var wbaStates = _wbaDeviceManager.ConnectionStates;
            int wbaConnectedCount = wbaStates.Count(kvp => kvp.Value);
            WbaDriverStatus = wbaStates.Count == 0
                ? "未配置WBA设备"
                : $"{wbaConnectedCount}/{wbaStates.Count} 已连接";

            WmDriverStatus = wmDriver.IsInitialized ? "已初始化" : "未初始化";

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

            StatusMessage = "设置已保存（已写入 config 目录 JSON）";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings");
            StatusMessage = "保存失败: " + ex.Message;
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
            EmailTestStatusText = "邮件配置已保存";
            StatusMessage = "邮件配置已保存";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save email settings");
            EmailTestStatusIcon = "✖";
            EmailTestStatusColor = "#FF1744";
            EmailTestStatusText = "邮件配置保存失败";
            StatusMessage = "邮件配置保存失败: " + ex.Message;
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

            StatusMessage = "正在调用邮件 API...";
            await _emailService.SendTestEmailAsync();
            _consecutiveEmailFailureCount = 0;
            EmailTestStatusIcon = "✔";
            EmailTestStatusColor = "#00E676";
            EmailTestStatusText = "测试请求发送成功";
            StatusMessage = "测试邮件已通过 API 发送";
        }
        catch (Exception ex)
        {
            _consecutiveEmailFailureCount++;
            EmailTestStatusIcon = "✖";
            EmailTestStatusColor = "#FF1744";
            EmailTestStatusText = "测试邮件发送失败";
            StatusMessage = "发送失败: " + ex.Message;

            if (_consecutiveEmailFailureCount >= 3)
            {
                Growl.WarningGlobal("邮件发送连续失败，请检查邮件 API 地址、收件人配置和网络连通性。");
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
            error = "请先填写邮件 API 地址";
            return false;
        }

        if (!Uri.TryCreate(EmailApiUrl, UriKind.Absolute, out var apiUri)
            || (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps))
        {
            error = "邮件 API 地址无效";
            return false;
        }

        var addressCount = GetRecipientAddresses().Count;
        if (addressCount == 0)
        {
            error = "请先填写至少一个收件人";
            return false;
        }

        if (addressCount > EmailConfig.MaxRecipientCount)
        {
            error = $"收件人最多 {EmailConfig.MaxRecipientCount} 个";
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
            StatusMessage = "正在测试TMS连接...";
            var ok = await _tmsService.TestConnectionAsync();
            StatusMessage = ok ? "TMS连接成功" : "TMS连接失败";
            TmsSyncStatus = _tmsService.SyncStatusSummary;
        }
        catch (Exception ex)
        {
            StatusMessage = "连接失败: " + ex.Message;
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
            StatusMessage = "TMS 配置已保存（config/TmsConfig.json）";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save TMS settings");
            StatusMessage = "TMS 保存失败: " + ex.Message;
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
            AcqParamsStatus = $"已应用 — PD间隔{SamplingIntervalMs}ms, WM每{WmSweepEveryN}次, WBA每{WbaSweepEveryN}次, DB每{DbWriteEveryN}次";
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
            AcqParamsStatus = "应用失败: " + ex.Message;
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
        WatchdogStatus = _autoStartService.IsWatchdogRunning() ? "看门狗：运行中" : "看门狗：未运行";
    }

    // ── 设备诊断 ─────────────────────────────────────────────────────

    [RelayCommand]
    private async Task RunDiagnostics()
    {
        if (IsDiagnosticsRunning) return;
        IsDiagnosticsRunning = true;
        StatusMessage = "设备诊断运行中（采集将临时暂停）...";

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
            StatusMessage = "诊断失败: " + ex.Message;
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
            StatusMessage = $"扫描完成：{pdCount} 个 PD USB 设备，{wbaCount} 个串口识别为 WBA（共 {comCount} 个 COM 口）";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Device scan failed");
            StatusMessage = "扫描失败: " + ex.Message;
        }
    }

    [RelayCommand]
    private void GenerateConfigSnippet()
    {
        ConfigSnippet = _diagnosticsService.BuildDriverConfigSnippet(DiscoveredDevices.Where(d => d.IsSelected));

        if (string.IsNullOrEmpty(ConfigSnippet))
        {
            StatusMessage = "未发现可接入设备：请先「扫描并识别设备」，或勾选发现的 PD / WBA 设备";
            return;
        }

        StatusMessage = "接入配置已生成（含通道模板与 WBA 设备），可直接编辑通道 Spec 后「应用并重启」";
    }

    [RelayCommand]
    private void CopyConfigSnippet()
    {
        if (string.IsNullOrWhiteSpace(ConfigSnippet)) return;
        Clipboard.SetText(ConfigSnippet);
        StatusMessage = "接入配置已复制到剪贴板";
    }

    [RelayCommand]
    private void ApplyDiscoveredConfig()
    {
        try
        {
            if (!_diagnosticsService.TryApplyDriverConfig(ConfigSnippet, out var error))
            {
                StatusMessage = "应用失败: " + error;
                return;
            }

            var choice = System.Windows.MessageBox.Show(
                "接入配置已写入 config/DriverConfig.json（优先级高于 appsettings.json 的 Driver 节，原文件未改动）。\n程序需要重启以加载新配置，是否立即重启？",
                "应用接入配置",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.OK)
            {
                RestartApplication();
                return;
            }

            StatusMessage = "配置已写入，重启程序后生效";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Apply discovered config failed");
            StatusMessage = "应用失败: " + ex.Message;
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
                message + "。\n是否立即重启以恢复原配置？",
                "撤销向导配置",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.OK)
            {
                RestartApplication();
                return;
            }

            StatusMessage = message + "（重启后生效）";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Undo wizard config failed");
            StatusMessage = "撤销失败: " + ex.Message;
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
