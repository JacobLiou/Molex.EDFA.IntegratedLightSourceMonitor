using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Localization;
using Microsoft.Extensions.Options;
using Serilog;

namespace LightSourceMonitor.ViewModels;

/// <summary>主窗口全局状态（枚举而非本地化文本，XAML 触发器据此判定颜色）。</summary>
public enum GlobalStatusKind
{
    Normal,
    Alarm
}

public partial class MainViewModel : ObservableObject
{
    private readonly IServiceProvider _services;
    private readonly ILocalizationService _localization;
    private readonly DispatcherTimer _uptimeTimer;
    private DateTime _startTime;
    private readonly Dictionary<int, object?> _pageCache = new();

    [ObservableProperty] private object? _currentPage;
    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private string _uptimeText = "00:00:00";
    [ObservableProperty] private GlobalStatusKind _globalStatus = GlobalStatusKind.Normal;
    [ObservableProperty] private string _globalStatusText = "";
    [ObservableProperty] private string _globalStatusColor = "#00E676";
    [ObservableProperty] private string _lastAcquisitionTime = "--";
    [ObservableProperty] private bool _isSimulationMode;

    public MainViewModel(IServiceProvider services, IOptions<DriverSettings> driverOptions, ILocalizationService localization)
    {
        _services = services;
        _localization = localization;
        _startTime = DateTime.Now;
        IsSimulationMode = string.Equals(driverOptions.Value.Mode, "Simulated", StringComparison.OrdinalIgnoreCase);

        GlobalStatusText = localization.GetString("App.StatusNormal");
        localization.LanguageChanged += OnLanguageChanged;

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
                    1 => _services.GetService(typeof(TrendViewModel)),
                    2 => _services.GetService(typeof(AlarmViewModel)),
                    3 => _services.GetService(typeof(SettingsViewModel)),
                    _ => CurrentPage
                };
                _pageCache[index] = page;
            }

            CurrentPage = page;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to navigate to page index {Index}", index);
        }
    }

    public void UpdateGlobalStatus(GlobalStatusKind status, string color)
    {
        GlobalStatus = status;
        GlobalStatusColor = color;
        GlobalStatusText = _localization.GetString(
            status == GlobalStatusKind.Alarm ? "App.StatusAlarm" : "App.StatusNormal");
    }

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
        GlobalStatusText = _localization.GetString(
            GlobalStatus == GlobalStatusKind.Alarm ? "App.StatusAlarm" : "App.StatusNormal");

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
