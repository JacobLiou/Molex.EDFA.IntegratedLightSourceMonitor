using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Topology;
using Microsoft.Extensions.Options;
using Serilog;

namespace LightSourceMonitor.ViewModels;

public enum TopologyDeviceKind
{
    Pd,
    Wba,
    Unknown
}

/// <summary>通道小方格：拓扑上最小的状态单元（区带色 + 新告警闪烁）。</summary>
public partial class TopologyChannelChipViewModel : ObservableObject
{
    public int ChannelId { get; init; }
    public string ChannelName { get; init; } = "";

    [ObservableProperty] private string _valueDisplay = "---";
    [ObservableProperty] private string _lastUpdate = "--";
    [ObservableProperty] private TopologyZone _zone = TopologyZone.None;
    [ObservableProperty] private bool _isFlashing;

    internal TopologyDeviceViewModel? Device { get; set; }
}

/// <summary>槽位上的设备（PD：通道聚合区带；WBA：在线性 + 环境角标；Unknown：采集配置缺失，黄警示）。</summary>
public partial class TopologyDeviceViewModel : ObservableObject
{
    public string DeviceSn { get; init; } = "";
    public string SlotLabel { get; init; } = "";
    public int SlotPosition { get; init; }
    public TopologyDeviceKind Kind { get; init; }

    [ObservableProperty] private bool _isOnline;
    [ObservableProperty] private string _environmentText = "";
    [ObservableProperty] private TopologyZone _zone = TopologyZone.None;
    [ObservableProperty] private bool _isFlashing;

    public ObservableCollection<TopologyChannelChipViewModel> Channels { get; } = new();
}

/// <summary>机柜：状态 = 其下设备最坏区带（最坏优先传播）。</summary>
public partial class TopologyRackViewModel : ObservableObject
{
    /// <summary>机房俯视 Canvas 的机柜格尺寸（含间隙，画布定位与页面尺寸换算共用）。</summary>
    public const double RackCellWidth = 176;
    public const double RackCellHeight = 196;

    public string RackId { get; init; } = "";
    public string Name { get; init; } = "";
    public int Row { get; init; }
    public int Column { get; init; }

    /// <summary>Canvas 定位（机房俯视图）。</summary>
    public double CanvasX => Column * RackCellWidth;
    public double CanvasY => Row * RackCellHeight;

    [ObservableProperty] private TopologyZone _zone = TopologyZone.None;
    [ObservableProperty] private bool _isFlashing;
    [ObservableProperty] private string _summaryText = "";

    public ObservableCollection<TopologyDeviceViewModel> Devices { get; } = new();
}

/// <summary>
/// 机房物理拓扑页 ViewModel（Phase A：只读渲染 + 告警联动）。
/// 纯订阅：采集/告警/在线事件均来自单例服务，本 VM 不产生任何反向控制流（Intension §7.6）。
/// </summary>
public partial class TopologyViewModel : ObservableObject, IDisposable
{
    private bool _disposed;
    private readonly IAcquisitionService _acquisitionService;
    private readonly IAlarmService _alarmService;
    private readonly ILocalizationService _localization;
    private readonly TimeSpan _staleAfter;
    private readonly Dictionary<int, TopologyChannelChipViewModel> _chipMap = new();
    private readonly Dictionary<string, List<TopologyDeviceViewModel>> _devicesBySn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _wbaLastSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>新告警闪烁兜底停止（无 ack 机制的简化：闪 30s 后常亮，恢复后随区带转绿）。</summary>
    private readonly DispatcherTimer _flashStopTimer;
    /// <summary>陈旧/WBA 在线判定周期刷新（无新数据时也要把旧值变灰，no-data 必须显式可见）。</summary>
    private readonly DispatcherTimer _staleRefreshTimer;

    [ObservableProperty] private string _siteName = "";
    [ObservableProperty] private bool _isConfigured;
    [ObservableProperty] private string _headerStatusText = "";
    [ObservableProperty] private TopologyZone _headerZone = TopologyZone.None;
    [ObservableProperty] private TopologyRackViewModel? _selectedRack;

    /// <summary>机柜下钻：点击机房俯视中的机柜色块，右侧显示其槽位/设备/通道详情。</summary>
    [RelayCommand]
    private void SelectRack(TopologyRackViewModel rack) => SelectedRack = rack;

    public ObservableCollection<TopologyRackViewModel> Racks { get; } = new();
    public ObservableCollection<TopologyDeviceViewModel> UnplacedDevices { get; } = new();

    public TopologyViewModel(
        IOptions<TopologySettings> topologyOptions,
        IOptions<DriverSettings> driverOptions,
        IChannelCatalog channelCatalog,
        IAcquisitionService acquisitionService,
        IAlarmService alarmService,
        ILocalizationService localization)
    {
        _acquisitionService = acquisitionService;
        _alarmService = alarmService;
        _localization = localization;
        _staleAfter = alarmService.LiveStateStaleAfter;

        var settings = topologyOptions.Value;
        var driver = driverOptions.Value;
        SiteName = string.IsNullOrWhiteSpace(settings.SiteName)
            ? localization.GetString("Topology.DefaultSiteName")
            : settings.SiteName;

        BuildTopology(settings, driver, channelCatalog);
        IsConfigured = Racks.Count > 0;

        _acquisitionService.DataAcquired += OnDataAcquired;
        _acquisitionService.WbaTelemetryAcquired += OnWbaTelemetryAcquired;
        _acquisitionService.PdDeviceConnectionChanged += OnPdDeviceConnectionChanged;
        _alarmService.AlarmRaised += OnAlarmRaised;
        _alarmService.GlobalStatusChanged += OnGlobalStatusChanged;

        _flashStopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _flashStopTimer.Tick += (_, _) => StopAllFlashing();

        _staleRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _staleRefreshTimer.Tick += (_, _) => RefreshZones();
        _staleRefreshTimer.Start();

        UpdateHeaderStatus(_alarmService.CurrentStatus);
        RefreshZones();
    }

    // ── 拓扑组装 ────────────────────────────────────────────────

    private void BuildTopology(TopologySettings settings, DriverSettings driver, IChannelCatalog channelCatalog)
    {
        var validation = settings.Validate(driver);
        foreach (var warning in validation.Warnings)
            Log.Warning(warning);
        foreach (var error in validation.Errors)
            Log.Error(error);

        var pdSns = driver.GetEffectiveDevices().Select(d => d.DeviceSN).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wbaSns = driver.GetEffectiveWbaDevices().Select(d => d.DeviceSN).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var channelsBySn = channelCatalog.GetAllChannels()
            .GroupBy(c => c.DeviceSN, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rackSettings in settings.Racks)
        {
            var rack = new TopologyRackViewModel
            {
                RackId = rackSettings.RackId,
                Name = string.IsNullOrWhiteSpace(rackSettings.Name) ? rackSettings.RackId : rackSettings.Name,
                Row = rackSettings.Row,
                Column = rackSettings.Column
            };

            foreach (var slot in rackSettings.Slots.OrderBy(s => s.Position))
            {
                var device = CreateDevice(slot.DeviceSn, slot.Position, slot.Label, pdSns, wbaSns, channelsBySn);
                rack.Devices.Add(device);
                occupied.Add(slot.DeviceSn);
            }

            Racks.Add(rack);
        }

        // 未放置设备收纳区：采集域存在但拓扑未摆放（同样订阅事件、显示状态）
        foreach (var sn in pdSns.Concat(wbaSns).Where(sn => !occupied.Contains(sn)))
            UnplacedDevices.Add(CreateDevice(sn, 0, "", pdSns, wbaSns, channelsBySn));
    }

    private TopologyDeviceViewModel CreateDevice(
        string deviceSn,
        int slotPosition,
        string slotLabel,
        HashSet<string> pdSns,
        HashSet<string> wbaSns,
        Dictionary<string, List<LaserChannel>> channelsBySn)
    {
        var kind = pdSns.Contains(deviceSn) ? TopologyDeviceKind.Pd
            : wbaSns.Contains(deviceSn) ? TopologyDeviceKind.Wba
            : TopologyDeviceKind.Unknown;

        var device = new TopologyDeviceViewModel
        {
            DeviceSn = deviceSn,
            SlotPosition = slotPosition,
            SlotLabel = slotLabel,
            Kind = kind
        };

        if (kind == TopologyDeviceKind.Pd
            && channelsBySn.TryGetValue(deviceSn, out var channels))
        {
            foreach (var channel in channels.OrderBy(c => c.ChannelIndex))
            {
                var chip = new TopologyChannelChipViewModel
                {
                    ChannelId = channel.Id,
                    ChannelName = channel.ChannelName,
                    Device = device
                };
                device.Channels.Add(chip);
                _chipMap[channel.Id] = chip;
            }
        }

        if (!_devicesBySn.TryGetValue(deviceSn, out var list))
        {
            list = new List<TopologyDeviceViewModel>();
            _devicesBySn[deviceSn] = list;
        }
        list.Add(device);

        return device;
    }

    // ── 事件联动（后台线程触发，统一 marshal 到 UI 线程）──────────

    private void OnDataAcquired(Dictionary<int, MeasurementRecord> records)
    {
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            foreach (var (channelId, record) in records)
            {
                if (_chipMap.TryGetValue(channelId, out var chip))
                {
                    chip.ValueDisplay = record.Power.ToString("F2");
                    chip.LastUpdate = record.Timestamp.ToString("HH:mm:ss");
                }
            }

            RefreshZones();
        });
    }

    private void OnWbaTelemetryAcquired(IReadOnlyDictionary<string, WbaTelemetrySnapshot> snapshots)
    {
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            foreach (var (sn, snapshot) in snapshots)
            {
                _wbaLastSeen[sn] = DateTime.Now;
                if (!_devicesBySn.TryGetValue(sn, out var devices))
                    continue;

                var caseTemp = snapshot.Temperatures is { Length: > 0 } ? snapshot.Temperatures[0] : (double?)null;
                foreach (var device in devices)
                {
                    device.IsOnline = true;
                    if (caseTemp.HasValue)
                        device.EnvironmentText = $"{caseTemp.Value:F1} °C";
                }
            }

            RefreshWbaStaleness();
        });
    }

    private void OnPdDeviceConnectionChanged(IReadOnlyDictionary<string, bool> connections)
    {
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            foreach (var (sn, online) in connections)
            {
                if (_devicesBySn.TryGetValue(sn, out var devices))
                {
                    foreach (var device in devices)
                        device.IsOnline = online;
                }
            }

            RefreshZones();
        });
    }

    private void OnAlarmRaised(AlarmEvent alarm)
    {
        AsyncHelper.SafeDispatcherInvoke(() =>
        {
            if (_chipMap.TryGetValue(alarm.ChannelId, out var chip))
            {
                chip.IsFlashing = true;
                if (chip.Device is { } device)
                {
                    device.IsFlashing = true;
                    var rack = Racks.FirstOrDefault(r => r.Devices.Contains(device));
                    if (rack is not null)
                        rack.IsFlashing = true;
                }
            }

            _flashStopTimer.Stop();
            _flashStopTimer.Start();
        });
    }

    private void OnGlobalStatusChanged(GlobalAlarmSnapshot snapshot)
    {
        AsyncHelper.SafeDispatcherInvoke(() => UpdateHeaderStatus(snapshot));
    }

    private void UpdateHeaderStatus(GlobalAlarmSnapshot snapshot)
    {
        HeaderZone = snapshot.Level switch
        {
            GlobalAlarmLevel.Alarm => TopologyZone.Violation,
            GlobalAlarmLevel.Warning => TopologyZone.Approach,
            _ => TopologyZone.Normal
        };
        HeaderStatusText = snapshot.Level switch
        {
            GlobalAlarmLevel.Alarm => _localization.GetFormat("Topology.HeaderAlarm", snapshot.CriticalChannels + snapshot.WarningChannels),
            GlobalAlarmLevel.Warning => _localization.GetFormat("Topology.HeaderWarning", snapshot.WarningChannels + snapshot.ApproachChannels),
            _ => _localization.GetString("Topology.HeaderNormal")
        };
    }

    // ── 区带刷新（最坏优先：通道 → 设备 → 机柜）──────────────────

    private void RefreshZones()
    {
        var liveStates = _alarmService.GetLiveChannelStates();
        var now = DateTime.Now;

        foreach (var chip in _chipMap.Values)
        {
            var newZone = TopologyProjection.ToZone(
                liveStates.TryGetValue(chip.ChannelId, out var state) ? state : null,
                now,
                _staleAfter);

            chip.Zone = newZone;
            if (newZone != TopologyZone.Violation)
                chip.IsFlashing = false;
        }

        RefreshWbaStaleness();
        RecomputeAggregates();
    }

    /// <summary>WBA 在线陈旧判定：超时未见遥测则离线（灰）。</summary>
    private void RefreshWbaStaleness()
    {
        var now = DateTime.Now;
        foreach (var (sn, devices) in _devicesBySn)
        {
            if (devices.All(d => d.Kind != TopologyDeviceKind.Wba))
                continue;

            var online = _wbaLastSeen.TryGetValue(sn, out var lastSeen) && now - lastSeen <= _staleAfter;
            foreach (var device in devices.Where(d => d.Kind == TopologyDeviceKind.Wba))
                device.IsOnline = online;
        }
    }

    private void RecomputeAggregates()
    {
        foreach (var device in Racks.SelectMany(r => r.Devices).Concat(UnplacedDevices))
        {
            device.Zone = TopologyProjection.DeviceZone(
                device.Channels.Select(c => c.Zone),
                device.IsOnline || device.Kind == TopologyDeviceKind.Unknown);
            if (device.Zone != TopologyZone.Violation)
                device.IsFlashing = false;
        }

        foreach (var rack in Racks)
        {
            rack.Zone = TopologyProjection.WorstZone(rack.Devices.Select(d => d.Zone));
            if (rack.Zone != TopologyZone.Violation)
                rack.IsFlashing = false;

            var online = rack.Devices.Count(d => d.IsOnline);
            rack.SummaryText = _localization.GetFormat("Topology.RackSummary", online, rack.Devices.Count);
        }
    }

    private void StopAllFlashing()
    {
        _flashStopTimer.Stop();
        foreach (var chip in _chipMap.Values)
            chip.IsFlashing = false;
        foreach (var device in Racks.SelectMany(r => r.Devices).Concat(UnplacedDevices))
            device.IsFlashing = false;
        foreach (var rack in Racks)
            rack.IsFlashing = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _acquisitionService.DataAcquired -= OnDataAcquired;
        _acquisitionService.WbaTelemetryAcquired -= OnWbaTelemetryAcquired;
        _acquisitionService.PdDeviceConnectionChanged -= OnPdDeviceConnectionChanged;
        _alarmService.AlarmRaised -= OnAlarmRaised;
        _alarmService.GlobalStatusChanged -= OnGlobalStatusChanged;
        _flashStopTimer.Stop();
        _staleRefreshTimer.Stop();
    }
}
