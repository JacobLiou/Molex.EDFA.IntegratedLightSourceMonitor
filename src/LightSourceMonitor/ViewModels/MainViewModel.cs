using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Health;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Support;
using Microsoft.Extensions.Options;
using Serilog;

namespace LightSourceMonitor.ViewModels;

/// <summary>主窗口全局塔灯状态（枚举而非本地化文本，XAML 触发器据此判定颜色与动画）。</summary>
public enum GlobalStatusKind
{
    Normal,
    Warning,
    Alarm
}

public partial class MainViewModel : ObservableObject
{
    public const int AlarmPageIndex = 3;

    private readonly IServiceProvider _services;
    private readonly ILocalizationService _localization;
    private readonly IAlarmService _alarmService;
    private readonly IRuntimeHealthService _healthService;
    private readonly DispatcherTimer _uptimeTimer;
    private DateTime _startTime;
    private readonly Dictionary<int, object?> _pageCache = new();

    private GlobalAlarmSnapshot? _lastAlarmSnapshot;
    private volatile bool _pdDisconnected;

    [ObservableProperty] private object? _currentPage;
    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private string _uptimeText = "00:00:00";
    [ObservableProperty] private GlobalStatusKind _globalStatus = GlobalStatusKind.Normal;
    [ObservableProperty] private string _globalStatusText = "";
    [ObservableProperty] private string _globalStatusTooltip = "";
    [ObservableProperty] private string _lastAcquisitionTime = "--";
    [ObservableProperty] private RuntimeHealthLevel _systemHealth = RuntimeHealthLevel.Unknown;
    [ObservableProperty] private string _systemHealthText = "";
    [ObservableProperty] private string _systemHealthTooltip = "";
    [ObservableProperty] private bool _isSimulationMode;
    [ObservableProperty] private string _versionText = "";

    public MainViewModel(
        IServiceProvider services,
        IOptions<DriverSettings> driverOptions,
        ILocalizationService localization,
        IAlarmService alarmService,
        IAcquisitionService acquisitionService,
        IRuntimeHealthService healthService,
        IBuildInfoService buildInfoService)
    {
        _services = services;
        _localization = localization;
        _alarmService = alarmService;
        _healthService = healthService;
        _startTime = DateTime.Now;
        VersionText = $"v{buildInfoService.Current.Version}";
        IsSimulationMode = string.Equals(driverOptions.Value.Mode, "Simulated", StringComparison.OrdinalIgnoreCase);

        GlobalStatusText = localization.GetString("App.StatusNormal");
        GlobalStatusTooltip = localization.GetString("App.TooltipNormal");
        localization.LanguageChanged += OnLanguageChanged;

        // 塔灯数据源（均为单例服务，与页面生命周期无关）：
        // 告警活跃区间（每周期评估刷新）+ PD 设备连接（失明=红灯）。
        alarmService.GlobalStatusChanged += OnGlobalAlarmStatusChanged;
        acquisitionService.PdConnectionChanged += OnPdConnectionChanged;
        healthService.SnapshotChanged += OnRuntimeHealthChanged;
        UpdateRuntimeHealth(healthService.CurrentSnapshot);

        // 跨页 fly-to 路由（告警→拓扑 / 拓扑→趋势）：页面自身订阅消息做高亮/过滤，这里只负责切页。
        WeakReferenceMessenger.Default.Register(this, (MainViewModel r, FocusTopologyChannelMessage m) =>
            Helpers.AsyncHelper.SafeDispatcherInvoke(() => r.NavigateTo(1)));
        WeakReferenceMessenger.Default.Register(this, (MainViewModel r, FocusTrendChannelMessage m) =>
            Helpers.AsyncHelper.SafeDispatcherInvoke(() => r.NavigateTo(2)));

        _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uptimeTimer.Tick += (_, _) =>
        {
            var elapsed = DateTime.Now - _startTime;
            UptimeText = elapsed.Days > 0
                ? $"{elapsed.Days}d {elapsed.Hours:D2}h {elapsed.Minutes:D2}m"
                : $"{elapsed.Hours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        };
        _uptimeTimer.Start();
    }

    partial void OnSelectedNavIndexChanged(int value)
    {
        NavigateTo(value);
    }

    public void NavigateTo(int index)
    {
        try
        {
            if (!_pageCache.TryGetValue(index, out var page) || page == null)
            {
                page = index switch
                {
                    0 => _services.GetService(typeof(OverviewViewModel)),
                    1 => _services.GetService(typeof(TopologyViewModel)),
                    2 => _services.GetService(typeof(TrendViewModel)),
                    AlarmPageIndex => _services.GetService(typeof(AlarmViewModel)),
                    4 => _services.GetService(typeof(HealthViewModel)),
                    5 => _services.GetService(typeof(StabilityViewModel)),
                    6 => _services.GetService(typeof(SettingsViewModel)),
                    _ => CurrentPage
                };
                _pageCache[index] = page;
            }

            CurrentPage = page;
            // 同步左侧 navigation 选中项：程序化跳转（告警定位 fly-to / 拓扑双击进趋势）也必须更新导航选中态，
            // 否则页面内容变了而左侧 navigation 选中项停在旧页（用户报告的"没有对应转换"）
            SelectedNavIndex = index;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to navigate to page index {Index}", index);
        }
    }

    [RelayCommand]
    private void ShowHealth() => NavigateTo(4);

    private void OnRuntimeHealthChanged(RuntimeHealthSnapshot snapshot) =>
        Helpers.AsyncHelper.SafeDispatcherInvoke(() => UpdateRuntimeHealth(snapshot));

    private void UpdateRuntimeHealth(RuntimeHealthSnapshot snapshot)
    {
        SystemHealth = snapshot.OverallLevel;
        SystemHealthText = HealthReportBuilder.LevelText(_localization, snapshot.OverallLevel);
        LastAcquisitionTime = snapshot.DataTrustedUntil?.LocalDateTime.ToString("HH:mm:ss") ?? "--";
        SystemHealthTooltip = _localization.GetFormat("App.SystemHealthTooltip",
            snapshot.Sources.Count(s => s.Level == RuntimeHealthLevel.Critical),
            snapshot.Sources.Count(s => s.Level == RuntimeHealthLevel.Warning),
            HealthReportBuilder.LevelText(_localization, snapshot.Storage.Level),
            HealthReportBuilder.LevelText(_localization, snapshot.Email.Level),
            HealthReportBuilder.LevelText(_localization, snapshot.Tms.Level));
    }

    // ── 全局塔灯 ─────────────────────────────────────────────────

    /// <summary>告警快照刷新（评估线程触发，marshal 到 UI 线程）。</summary>
    private void OnGlobalAlarmStatusChanged(GlobalAlarmSnapshot snapshot)
    {
        Helpers.AsyncHelper.SafeDispatcherInvoke(() =>
        {
            _lastAlarmSnapshot = snapshot;
            RecomputeGlobalStatus();
        });
    }

    /// <summary>PD 设备连接变化（失明 → 红灯，塔灯语义：数据不可得本身就是故障）。</summary>
    private void OnPdConnectionChanged(bool connected)
    {
        Helpers.AsyncHelper.SafeDispatcherInvoke(() =>
        {
            _pdDisconnected = !connected;
            RecomputeGlobalStatus();
        });
    }

    private void RecomputeGlobalStatus()
    {
        var kind = _pdDisconnected
            ? GlobalStatusKind.Alarm
            : _lastAlarmSnapshot?.Level switch
            {
                GlobalAlarmLevel.Alarm => GlobalStatusKind.Alarm,
                GlobalAlarmLevel.Warning => GlobalStatusKind.Warning,
                _ => GlobalStatusKind.Normal
            };
        UpdateGlobalStatus(kind);
    }

    private static string StatusTextKey(GlobalStatusKind kind) => kind switch
    {
        GlobalStatusKind.Alarm => "App.StatusAlarm",
        GlobalStatusKind.Warning => "App.StatusWarning",
        _ => "App.StatusNormal"
    };

    /// <summary>设置塔灯状态：文本/tooltip 按当前语言即时取词，颜色随枚举由 XAML 触发器驱动。</summary>
    public void UpdateGlobalStatus(GlobalStatusKind kind)
    {
        GlobalStatus = kind;
        GlobalStatusText = _localization.GetString(StatusTextKey(kind));
        GlobalStatusTooltip = BuildStatusTooltip();
    }

    private string BuildStatusTooltip()
    {
        if (_pdDisconnected)
            return _localization.GetString("App.TooltipOffline");

        var snapshot = _lastAlarmSnapshot;
        if (snapshot == null
            || (snapshot.CriticalChannels == 0 && snapshot.WarningChannels == 0 && snapshot.ApproachChannels == 0))
            return _localization.GetString("App.TooltipNormal");

        return _localization.GetFormat("App.StatusTooltip",
            snapshot.CriticalChannels, snapshot.WarningChannels, snapshot.ApproachChannels);
    }

    // ── 采集心跳 / 导航 ───────────────────────────────────────────

    public void UpdateLastAcquisitionTime()
    {
        LastAcquisitionTime = DateTime.Now.ToString("HH:mm:ss");
    }

    public void UpdateLastAcquisitionTime(DateTime acquisitionTime)
    {
        LastAcquisitionTime = acquisitionTime.ToString("HH:mm:ss");
    }

    /// <summary>
    /// 语言热切换：页面缓存整体重建——
    /// XAML 静态文案由 DynamicResource 即时更新；ViewModel 侧文本（选项列表 / 状态串 / 图表轴名）
    /// 随页面重建（transient VM 重新构造）取新词。旧 VM 若订阅了服务事件则释放，避免重复订阅。
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        GlobalStatusText = _localization.GetString(StatusTextKey(GlobalStatus));
        GlobalStatusTooltip = BuildStatusTooltip();
        UpdateRuntimeHealth(_healthService.CurrentSnapshot);

        foreach (var page in _pageCache.Values)
        {
            if (page is IDisposable disposable)
                disposable.Dispose();
        }
        _pageCache.Clear();

        var index = SelectedNavIndex;
        CurrentPage = null;
        NavigateTo(index);
    }
}
