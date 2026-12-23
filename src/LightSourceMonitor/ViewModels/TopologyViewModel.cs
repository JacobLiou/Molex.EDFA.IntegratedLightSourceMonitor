using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using LightSourceMonitor.Helpers;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Acquisition;
using LightSourceMonitor.Services.Alarm;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Config;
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

/// <summary>拓扑页三视图模式：物理布局 / 光路拓扑 / 原始布局（设计器自由坐标）。</summary>
public enum TopologyViewMode
{
    Physical,
    Optical,
    Original
}

/// <summary>通道小方格：拓扑上最小的状态单元（区带色 + 新告警闪烁 + fly-to 焦点脉冲）。</summary>
public partial class TopologyChannelChipViewModel : ObservableObject
{
    public int ChannelId { get; init; }
    public string ChannelName { get; init; } = "";
    /// <summary>拓扑边端点计算用：通道在设备卡内的显示序号。</summary>
    public int DisplayIndex { get; init; }

    [ObservableProperty] private string _valueDisplay = "---";
    [ObservableProperty] private string _lastUpdate = "--";
    [ObservableProperty] private TopologyZone _zone = TopologyZone.None;
    [ObservableProperty] private bool _isFlashing;
    /// <summary>fly-to 焦点脉冲（告警页定位触发，数秒后自动平息）。</summary>
    [ObservableProperty] private bool _isFocusPulsed;

    internal TopologyNodeViewModel? Device { get; set; }
}

/// <summary>
/// 统一拓扑节点 VM（v2 图模型）：Rack（容器）/ Device / Splitter / Station 四类共用，
/// 物理布局与光路拓扑两个视图共享同一批节点实例（同一数据的两个投影）。
/// </summary>
public partial class TopologyNodeViewModel : ObservableObject
{
    // 节点渲染尺寸常量（连线端点计算与 XAML 模板保持一致）
    public const double DeviceWidth = 300;
    public const double DeviceHeaderHeight = 48;
    public const double DeviceChipRowHeight = 34;
    public const double SplitterWidth = 120;
    public const double SplitterHeight = 64;
    public const double StationWidth = 150;
    public const double StationHeight = 48;
    public const double RackWidth = 176;
    public const double RackHeight = 196;

    public string Id { get; init; } = "";
    public TopologyNodeKind Kind { get; init; }

    /// <summary>物理画布坐标（配置存储值）：机房俯视图机柜摆放 / 编辑器拖动位置。</summary>
    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>光路视图坐标：由 <see cref="TopologyViewModel.AssignOpticalLayout"/> 按图深度自动分列派生，不读取存储值。</summary>
    public double OpticalX { get; set; }
    public double OpticalY { get; set; }

    /// <summary>机柜包围框几何（原始布局：Frame = 子项包围盒 + 边距 + 标题条，BuildTopology 时计算）。</summary>
    public double FrameX { get; set; }
    public double FrameY { get; set; }
    public double FrameW { get; set; }
    public double FrameH { get; set; }
    public string Label { get; init; } = "";
    public string DeviceSn { get; init; } = "";

    /// <summary>机柜归属标签（ContainerId → 机柜 Label；光路设备卡副标题，空 = 不归属任何机柜）。</summary>
    [ObservableProperty] private string _containerLabel = "";

    public int PortCount { get; init; }
    public TopologyDeviceKind DeviceKind { get; init; }

    /// <summary>设备节点在采集域的归类（PD/WBA/未知）。</summary>
    public string KindText => Kind == TopologyNodeKind.Device ? DeviceKind.ToString() : "";

    [ObservableProperty] private bool _isOnline;
    [ObservableProperty] private string _environmentText = "";
    [ObservableProperty] private TopologyZone _zone = TopologyZone.None;
    [ObservableProperty] private bool _isFlashing;
    [ObservableProperty] private string _summaryText = "";
    /// <summary>影响面高亮：该节点处于当前溯源通道的下游路径上。</summary>
    [ObservableProperty] private bool _isInImpactPath;
    /// <summary>疑似公共源（分光器）：下游多条通道同时超限（Intension §2.5 指认的拓扑局部简化版）。</summary>
    [ObservableProperty] private bool _isSuspectedCommonSource;

    public ObservableCollection<TopologyChannelChipViewModel> Channels { get; } = new();
    public ObservableCollection<TopologyNodeViewModel> ContainedDevices { get; } = new();

    /// <summary>渲染尺寸（连线端点计算；设备高度随通道行数扩展）。</summary>
    public double Width => Kind switch
    {
        TopologyNodeKind.Device => DeviceWidth,
        TopologyNodeKind.Splitter => SplitterWidth,
        TopologyNodeKind.Station => StationWidth,
        _ => RackWidth
    };

    public double Height => Kind switch
    {
        TopologyNodeKind.Device => DeviceHeaderHeight + DeviceChipRowHeight * ((Channels.Count + 7) / 8),
        TopologyNodeKind.Splitter => SplitterHeight,
        TopologyNodeKind.Station => StationHeight,
        _ => RackHeight
    };
}

/// <summary>光路边：通道→节点 或 节点→节点（区带 = 源通道/源节点状态）。</summary>
public partial class TopologyLinkViewModel : ObservableObject
{
    /// <summary>通道源（与 <see cref="FromNode"/> 组合：FromNode 为承载该通道的设备节点）。</summary>
    public TopologyChannelChipViewModel? FromChip { get; init; }

    /// <summary>源节点（通道源 = 设备节点；节点源 = 上游图元如分光器）。</summary>
    public TopologyNodeViewModel FromNode { get; init; } = null!;

    public TopologyNodeViewModel ToNode { get; init; } = null!;

    [ObservableProperty] private TopologyZone _zone = TopologyZone.None;

    /// <summary>影响面高亮：该边处于当前溯源通道的下游路径上。</summary>
    [ObservableProperty] private bool _isInImpactPath;

    /// <summary>边起点（源设备右边缘，按通道序号纵向错开，避免多边重叠）。坐标取光路视图派生值。</summary>
    public double X1 => FromNode.OpticalX + FromNode.Width;
    public double Y1 => FromNode.OpticalY + TopologyNodeViewModel.DeviceHeaderHeight / 2
        + (FromChip?.DisplayIndex ?? 0) * TopologyNodeViewModel.DeviceChipRowHeight / 8;

    /// <summary>边终点（目标节点左边缘中心）。</summary>
    public double X2 => ToNode.OpticalX;
    public double Y2 => ToNode.OpticalY + ToNode.Height / 2;

    // ── 原始布局（存储 X/Y）链接几何：锚点 + 正交路由（与 TopologyDesigner 同源）──

    /// <summary>同节点对平行连线序号（0 = 最优锚点对，1+ 依次次优；BuildTopology 时分配）。</summary>
    [ObservableProperty] private int _pairOrdinal;
    partial void OnPairOrdinalChanged(int value) => OnPropertyChanged(string.Empty);

    private static (double X, double Y)[] AnchorsOf(TopologyNodeViewModel node) => new[]
    {
        (node.X, node.Y + node.Height / 2),
        (node.X + node.Width, node.Y + node.Height / 2),
        (node.X + node.Width / 2, node.Y),
        (node.X + node.Width / 2, node.Y + node.Height)
    };

    /// <summary>16 组锚点对按线长升序取第 PairOrdinal 组；Side：0=左 1=右（水平出入），2=上 3=下（垂直出入）。</summary>
    private (Point F, Point T, int FromSide, int ToSide) BestPair
    {
        get
        {
            var fromAnchors = AnchorsOf(FromNode);
            var toAnchors = AnchorsOf(ToNode);
            return fromAnchors
                .SelectMany((f, fi) => toAnchors.Select((t, ti) => (F: new Point(f.X, f.Y), T: new Point(t.X, t.Y), FromSide: fi, ToSide: ti)))
                .OrderBy(p => (p.F.X - p.T.X) * (p.F.X - p.T.X) + (p.F.Y - p.T.Y) * (p.F.Y - p.T.Y))
                .ElementAt(PairOrdinal % 16);
        }
    }

    public double RawX1 => BestPair.F.X;
    public double RawY1 => BestPair.F.Y;
    public double RawX2 => BestPair.T.X;
    public double RawY2 => BestPair.T.Y;

    /// <summary>原始布局正交折线路由点：同轴对 Z 形三段（中点坐标），混合对 L 形两段；相邻重复点去重。</summary>
    public PointCollection RawRoutePoints
    {
        get
        {
            var (f, t, fromSide, toSide) = BestPair;
            var fromHorizontal = fromSide <= 1;
            var toHorizontal = toSide <= 1;

            var points = new List<Point> { f };
            if (fromHorizontal && toHorizontal)
            {
                var midX = (f.X + t.X) / 2;
                points.Add(new Point(midX, f.Y));
                points.Add(new Point(midX, t.Y));
            }
            else if (!fromHorizontal && !toHorizontal)
            {
                var midY = (f.Y + t.Y) / 2;
                points.Add(new Point(f.X, midY));
                points.Add(new Point(t.X, midY));
            }
            else if (fromHorizontal)
            {
                points.Add(new Point(t.X, f.Y));
            }
            else
            {
                points.Add(new Point(f.X, t.Y));
            }
            points.Add(t);

            var result = new PointCollection();
            foreach (var p in points)
            {
                if (result.Count > 0)
                {
                    var last = result[^1];
                    if (Math.Abs(last.X - p.X) < 0.01 && Math.Abs(last.Y - p.Y) < 0.01)
                        continue;
                }
                result.Add(p);
            }
            return result;
        }
    }

    public string ToolTipText => FromChip is { } chip
        ? $"{chip.Device?.DeviceSn} {chip.ChannelName} → {ToNode.Label}"
        : $"{FromNode.Label} → {ToNode.Label}";
}

/// <summary>
/// 机房物理拓扑页 ViewModel（v2 统一图模型：物理布局 + 光路拓扑双视图，纯订阅）。
/// 采集/告警/在线事件均来自单例服务，本 VM 不产生任何反向控制流（Intension §7.6）。
/// </summary>
public partial class TopologyViewModel : ObservableObject, IDisposable
{
    private bool _disposed;
    private readonly IAcquisitionService _acquisitionService;
    private readonly IAlarmService _alarmService;
    private readonly ILocalizationService _localization;
    private readonly IRuntimeJsonConfigService _configService;
    private readonly DriverSettings _driverSettings;
    private readonly IChannelCatalog _channelCatalog;
    private readonly TimeSpan _staleAfter;
    private readonly Dictionary<int, TopologyChannelChipViewModel> _chipMap = new();
    private readonly Dictionary<string, List<TopologyNodeViewModel>> _devicesBySn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _wbaLastSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TopologyNodeViewModel> _nodeById = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>新告警闪烁兜底停止（无 ack 机制的简化：闪 30s 后常亮，恢复后随区带转绿）。</summary>
    private readonly DispatcherTimer _flashStopTimer;
    /// <summary>陈旧/WBA 在线判定周期刷新（无新数据时也要把旧值变灰，no-data 必须显式可见）。</summary>
    private readonly DispatcherTimer _staleRefreshTimer;

    [ObservableProperty] private string _siteName = "";
    [ObservableProperty] private bool _isConfigured;
    private TopologyViewMode _viewMode = TopologyViewMode.Physical;

    /// <summary>物理布局视图（机房布局）：机柜内嵌设备卡与通道 chips（§32 单层化）。</summary>
    public bool IsPhysicalView
    {
        get => _viewMode == TopologyViewMode.Physical;
        set { if (value) _viewMode = TopologyViewMode.Physical; OnIsPhysicalViewChanged(value); }
    }

    /// <summary>原始布局视图：设计器的自由绝对坐标布局（§新增第三视图，只读）。</summary>
    public bool IsOriginalView
    {
        get => _viewMode == TopologyViewMode.Original;
        set { if (value) _viewMode = TopologyViewMode.Original; OnPropertyChanged(); }
    }
    [ObservableProperty] private string _headerStatusText = "";
    [ObservableProperty] private TopologyZone _headerZone = TopologyZone.None;
    [ObservableProperty] private TopologyNodeViewModel? _selectedRack;
    [ObservableProperty] private double _graphWidth = 800;
    [ObservableProperty] private double _graphHeight = 600;
    [ObservableProperty] private double _rawGraphWidth = 800;
    [ObservableProperty] private double _rawGraphHeight = 600;

    /// <summary>影响面高亮激活中（点击告警通道触发，其余图元淡化）。</summary>
    [ObservableProperty] private bool _isImpactActive;

    /// <summary>光路视图选中态（视图切换 RadioButton 双向绑定；UIA/键盘路径不触发 Command，绑定才可靠）。</summary>
    public bool IsOpticalView
    {
        get => _viewMode == TopologyViewMode.Optical;
        set { if (value) _viewMode = TopologyViewMode.Optical; OnIsPhysicalViewChanged(IsPhysicalView); }
    }

    private void OnIsPhysicalViewChanged(bool value)
    {
        // 手动计算属性：视图模式变化时必须显式通知三个 bool 全部刷新，否则物理/原始视图不折叠
        OnPropertyChanged(nameof(IsPhysicalView));
        OnPropertyChanged(nameof(IsOpticalView));
        OnPropertyChanged(nameof(IsOriginalView));
        ClearImpact();
    }

    /// <summary>物理布局视图：机柜（容器）节点集合（点击下钻）。</summary>
    public ObservableCollection<TopologyNodeViewModel> RackNodes { get; } = new();

    /// <summary>光路拓扑视图：全部图元节点平铺（绝对坐标）。</summary>
    public ObservableCollection<TopologyNodeViewModel> GraphNodes { get; } = new();

    public ObservableCollection<TopologyLinkViewModel> Links { get; } = new();
    public ObservableCollection<TopologyNodeViewModel> UnplacedDevices { get; } = new();

    public TopologyViewModel(
        IOptions<TopologySettings> topologyOptions,
        IOptions<DriverSettings> driverOptions,
        IChannelCatalog channelCatalog,
        IAcquisitionService acquisitionService,
        IAlarmService alarmService,
        ILocalizationService localization,
        IRuntimeJsonConfigService configService)
    {
        _acquisitionService = acquisitionService;
        _alarmService = alarmService;
        _localization = localization;
        _configService = configService;
        _driverSettings = driverOptions.Value;
        _channelCatalog = channelCatalog;
        _staleAfter = alarmService.LiveStateStaleAfter;

        Rebuild(topologyOptions.Value);

        _acquisitionService.DataAcquired += OnDataAcquired;
        _acquisitionService.WbaTelemetryAcquired += OnWbaTelemetryAcquired;
        _acquisitionService.PdDeviceConnectionChanged += OnPdDeviceConnectionChanged;
        _alarmService.AlarmRaised += OnAlarmRaised;
        _alarmService.GlobalStatusChanged += OnGlobalStatusChanged;
        WeakReferenceMessenger.Default.Register(this, (TopologyViewModel r, FocusTopologyChannelMessage m) =>
            OnFocusTopologyChannel(r, m));

        _flashStopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _flashStopTimer.Tick += (_, _) => StopAllFlashing();

        _staleRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _staleRefreshTimer.Tick += (_, _) => RefreshZones();
        _staleRefreshTimer.Start();

        UpdateHeaderStatus(_alarmService.CurrentStatus);
        RefreshZones();
        SetupAutoReload();
    }

    // ── 布局自动重载（编译期 → 运行期：设计器落盘即自动应用，无需手动按钮）──
    private FileSystemWatcher? _layoutWatcher;
    private DispatcherTimer? _layoutDebounce;

    private void SetupAutoReload()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "config");
        if (!Directory.Exists(dir))
            return;

        _layoutWatcher = new FileSystemWatcher(dir, "TopologyConfig.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true
        };
        _layoutWatcher.Changed += (_, _) => ScheduleAutoReload();
        _layoutWatcher.Created += (_, _) => ScheduleAutoReload();
        _layoutWatcher.Renamed += (_, _) => ScheduleAutoReload();

        _layoutDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _layoutDebounce.Tick += async (_, _) =>
        {
            _layoutDebounce.Stop();
            await ReloadLayoutAsync();
        };
    }

    /// <summary>去抖 500ms：文件系统事件密集时只在写盘稳定后重载一次（避免读到写途中的配置）。</summary>
    private void ScheduleAutoReload()
    {
        _layoutDebounce?.Stop();
        _layoutDebounce?.Start();
    }

    /// <summary>（重入）从配置重建运行视图（编辑器保存后的热重建路径）。</summary>
    private void Rebuild(TopologySettings settings)
    {
        _chipMap.Clear();
        _devicesBySn.Clear();
        _wbaLastSeen.Clear();
        _nodeById.Clear();
        RackNodes.Clear();
        GraphNodes.Clear();
        Links.Clear();
        UnplacedDevices.Clear();
        SelectedRack = null;

        SiteName = string.IsNullOrWhiteSpace(settings.SiteName)
            ? _localization.GetString("Topology.DefaultSiteName")
            : settings.SiteName;

        BuildTopology(settings, _driverSettings, _channelCatalog);
        IsConfigured = RackNodes.Count > 0 || GraphNodes.Count > 0;
        var visualNodes = GraphNodes.Where(n => n.Kind != TopologyNodeKind.Rack).ToList();
        GraphWidth = Math.Max(800, visualNodes.Count == 0 ? 0 : visualNodes.Max(n => n.OpticalX + n.Width) + 60);
        GraphHeight = Math.Max(600, visualNodes.Count == 0 ? 0 : visualNodes.Max(n => n.OpticalY + n.Height) + 60);
        RawGraphWidth = Math.Max(800, visualNodes.Count == 0 ? 0 : visualNodes.Max(n => n.X + n.Width) + 60);
        RawGraphHeight = Math.Max(600, visualNodes.Count == 0 ? 0 : visualNodes.Max(n => n.Y + n.Height) + 60);
    }

    // ── 拓扑组装（v2 图模型）────────────────────────────────────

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
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.ChannelIndex).ToList(), StringComparer.OrdinalIgnoreCase);
        var occupiedSns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) 节点：Rack（容器）/ Device / Splitter / Station
        foreach (var nodeSettings in settings.Nodes)
        {
            var node = CreateNode(nodeSettings, pdSns, wbaSns, channelsBySn);
            GraphNodes.Add(node);
            _nodeById[node.Id] = node;

            if (node.Kind == TopologyNodeKind.Rack)
                RackNodes.Add(node);

            if (node.Kind == TopologyNodeKind.Device && !string.IsNullOrWhiteSpace(node.DeviceSn))
            {
                occupiedSns.Add(node.DeviceSn);
                var rack = !string.IsNullOrWhiteSpace(nodeSettings.ContainerId)
                    && _nodeById.TryGetValue(nodeSettings.ContainerId, out var container)
                    && container.Kind == TopologyNodeKind.Rack
                    ? container
                    : null;
                rack?.ContainedDevices.Add(node);
            }
        }

        // 机柜归属标签（后解析：机柜可能后于设备出现；按 SN 关联，CreateDeviceNode 的 Id 为 dev-{SN}）
        var containerBySn = settings.Nodes.Where(n => n.Kind == TopologyNodeKind.Device)
            .ToDictionary(n => n.DeviceSn, n => n.ContainerId, StringComparer.OrdinalIgnoreCase);
        foreach (var node in GraphNodes.Where(n => n.Kind == TopologyNodeKind.Device))
        {
            if (containerBySn.TryGetValue(node.DeviceSn, out var cid) && !string.IsNullOrWhiteSpace(cid)
                && _nodeById.TryGetValue(cid, out var container) && container.Kind == TopologyNodeKind.Rack)
                node.ContainerLabel = container.Label;
        }

        // 2) 边：通道源（SN+Index 解析为 chip）/ 节点源
        foreach (var linkSettings in settings.Links)
        {
            if (!_nodeById.TryGetValue(linkSettings.ToNodeId, out var toNode))
                continue;

            TopologyChannelChipViewModel? fromChip = null;
            TopologyNodeViewModel? fromNode = null;

            if (!string.IsNullOrWhiteSpace(linkSettings.FromDeviceSn)
                && _devicesBySn.TryGetValue(linkSettings.FromDeviceSn, out var candidates))
            {
                var device = candidates.FirstOrDefault(d => d.Kind == TopologyNodeKind.Device);
                fromChip = device?.Channels.FirstOrDefault(c => c.DisplayIndex == linkSettings.FromChannelIndex);
                fromNode = device;
            }

            if (fromNode is null && !string.IsNullOrWhiteSpace(linkSettings.FromNodeId))
                _nodeById.TryGetValue(linkSettings.FromNodeId, out fromNode);

            if (fromNode is null)
                continue;

            Links.Add(new TopologyLinkViewModel { FromChip = fromChip, FromNode = fromNode, ToNode = toNode });
        }

        // 平行连线锚点对序号（原始布局：同节点对多条连线取次优锚点对错开）
        foreach (var group in Links.GroupBy(l => (l.FromNode, l.ToNode)))
        {
            var ordinal = 0;
            foreach (var link in group)
                link.PairOrdinal = ordinal++;
        }

        // 机柜包围框几何（原始布局：Frame = 子项包围盒 + 边距 + 标题条，与设计器同源）
        foreach (var rack in RackNodes)
        {
            var children = rack.ContainedDevices.ToList();
            if (children.Count == 0)
            {
                rack.FrameX = rack.X;
                rack.FrameY = rack.Y;
                rack.FrameW = 220;
                rack.FrameH = 160;
                continue;
            }
            var minX = children.Min(c => c.X) - 16;
            var minY = children.Min(c => c.Y) - 16 - 34;
            var maxRight = children.Max(c => c.X + c.Width) + 16;
            var maxBottom = children.Max(c => c.Y + c.Height) + 16;
            rack.FrameX = minX;
            rack.FrameY = minY;
            rack.FrameW = Math.Max(220, maxRight - minX);
            rack.FrameH = Math.Max(160, maxBottom - minY);
        }

        // 3) 未放置设备收纳区：采集域存在但拓扑未摆放
        foreach (var sn in pdSns.Concat(wbaSns).Where(sn => !occupiedSns.Contains(sn)))
            UnplacedDevices.Add(CreateDeviceNode(sn, 0, 0, "", TopologyDeviceKind.Unknown, channelsBySn, pdSns, wbaSns));

        AssignOpticalLayout();
    }

    /// <summary>
    /// 光路视图坐标自动派生：存储 X/Y 只服务物理俯视与编辑器，光路是逻辑投影——
    /// 按图深度分列（设备=0，沿 link 取最长路径传播；不连通节点归入末尾列），列内纵向堆叠。
    /// 任何配置下光路视图都自动呈「设备 → 分光 → 工位」左到右流向，无需手摆第二套坐标。
    /// </summary>
    private void AssignOpticalLayout()
    {
        const double margin = 30;
        const double columnGap = 170;
        const double rowGap = 46;

        var visual = GraphNodes.Where(n => n.Kind != TopologyNodeKind.Rack).ToList();
        if (visual.Count == 0)
            return;

        var depth = visual.ToDictionary(n => n, n => n.Kind == TopologyNodeKind.Device ? 0 : -1);
        for (var pass = 0; pass < visual.Count; pass++)
        {
            var changed = false;
            foreach (var link in Links)
            {
                if (depth.TryGetValue(link.FromNode, out var fromDepth) && fromDepth >= 0
                    && depth.TryGetValue(link.ToNode, out var toDepth) && toDepth < fromDepth + 1)
                {
                    depth[link.ToNode] = fromDepth + 1;
                    changed = true;
                }
            }
            if (!changed)
                break;
        }

        var orphanDepth = depth.Values.Where(d => d >= 0).DefaultIfEmpty(0).Max() + 1;
        foreach (var node in visual.Where(n => depth[n] < 0))
            depth[node] = orphanDepth;

        var x = margin;
        foreach (var column in visual.GroupBy(n => depth[n]).OrderBy(g => g.Key))
        {
            var y = margin;
            foreach (var node in column)
            {
                node.OpticalX = x;
                node.OpticalY = y;
                y += node.Height + rowGap;
            }
            x += column.Max(n => n.Width) + columnGap;
        }
    }

    private TopologyNodeViewModel CreateNode(
        TopologyNodeSettings nodeSettings,
        HashSet<string> pdSns,
        HashSet<string> wbaSns,
        Dictionary<string, List<LaserChannel>> channelsBySn)
    {
        if (nodeSettings.Kind == TopologyNodeKind.Device)
        {
            return CreateDeviceNode(
                nodeSettings.DeviceSn, nodeSettings.X, nodeSettings.Y, nodeSettings.Label,
                TopologyDeviceKind.Unknown, channelsBySn, pdSns, wbaSns);
        }

        return new TopologyNodeViewModel
        {
            Id = nodeSettings.Id,
            Kind = nodeSettings.Kind,
            X = nodeSettings.X,
            Y = nodeSettings.Y,
            Label = nodeSettings.Label,
            PortCount = nodeSettings.PortCount
        };
    }

    private TopologyNodeViewModel CreateDeviceNode(
        string deviceSn,
        double x,
        double y,
        string label,
        TopologyDeviceKind kindFallback,
        Dictionary<string, List<LaserChannel>> channelsBySn,
        HashSet<string>? pdSns,
        HashSet<string>? wbaSns)
    {
        var kind = pdSns != null && pdSns.Contains(deviceSn) ? TopologyDeviceKind.Pd
            : wbaSns != null && wbaSns.Contains(deviceSn) ? TopologyDeviceKind.Wba
            : kindFallback;

        var device = new TopologyNodeViewModel
        {
            Id = $"dev-{deviceSn}",
            Kind = TopologyNodeKind.Device,
            X = x,
            Y = y,
            Label = label,
            DeviceSn = deviceSn,
            DeviceKind = kind
        };

        if (kind == TopologyDeviceKind.Pd
            && channelsBySn.TryGetValue(deviceSn, out var channels))
        {
            foreach (var channel in channels)
            {
                var chip = new TopologyChannelChipViewModel
                {
                    ChannelId = channel.Id,
                    ChannelName = channel.ChannelName,
                    DisplayIndex = channel.ChannelIndex,
                    Device = device
                };
                device.Channels.Add(chip);
                _chipMap[channel.Id] = chip;
            }
        }

        if (!_devicesBySn.TryGetValue(deviceSn, out var list))
        {
            list = new List<TopologyNodeViewModel>();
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
                    foreach (var rack in RackNodes.Where(r => r.ContainedDevices.Contains(device)))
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

    // ── fly-to / 影响面 / 趋势跳转（B3 + C1）─────────────────────

    /// <summary>告警页定位（fly-to）：切物理视图、展开所在机柜、通道白框脉冲数秒。</summary>
    private void OnFocusTopologyChannel(TopologyViewModel recipient, FocusTopologyChannelMessage message)
    {
        AsyncHelper.SafeDispatcherInvoke(() => FocusChannel(message.ChannelId));
    }

    private void FocusChannel(int channelId)
    {
        if (!_chipMap.TryGetValue(channelId, out var chip))
            return;

        IsPhysicalView = true;
        if (chip.Device is { } device)
        {
            var rack = RackNodes.FirstOrDefault(r => r.ContainedDevices.Contains(device));
            if (rack is not null)
                SelectedRack = rack;
        }

        foreach (var other in _chipMap.Values)
            other.IsFocusPulsed = false;
        chip.IsFocusPulsed = true;

        var pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        pulseTimer.Tick += (_, _) =>
        {
            pulseTimer.Stop();
            chip.IsFocusPulsed = false;
        };
        pulseTimer.Start();
    }

    /// <summary>chip 单击：切换该通道的影响面高亮（光路视图；再点一次或点空白取消）。</summary>
    [RelayCommand]
    private void ChipClicked(TopologyChannelChipViewModel chip)
    {
        if (IsImpactActive && ReferenceEquals(_impactSourceChip, chip))
        {
            ClearImpact();
            return;
        }

        _impactSourceChip = chip;
        var path = TopologyImpactTrace.TraceDownstream(Links, chip);
        var pathLinks = path.Links.ToHashSet();
        var pathNodes = path.Nodes.ToHashSet();

        foreach (var link in Links)
            link.IsInImpactPath = pathLinks.Contains(link);
        foreach (var node in GraphNodes)
            node.IsInImpactPath = pathNodes.Contains(node);
        IsImpactActive = true;
    }

    private TopologyChannelChipViewModel? _impactSourceChip;

    /// <summary>清除影响面高亮（点空白/切换视图/再次点击同通道）。</summary>
    [RelayCommand]
    private void ClearImpact()
    {
        _impactSourceChip = null;
        IsImpactActive = false;
        foreach (var link in Links)
            link.IsInImpactPath = false;
        foreach (var node in GraphNodes)
            node.IsInImpactPath = false;
    }

    /// <summary>chip 双击：跳趋势页查看该通道曲线。</summary>
    [RelayCommand]
    private void ChipDoubleClicked(TopologyChannelChipViewModel chip) =>
        WeakReferenceMessenger.Default.Send(new FocusTrendChannelMessage(chip.ChannelId));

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

    // ── 区带刷新（最坏优先：通道 → 设备 → 分光器/工位 → 边 → 机柜）──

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
            if (devices.All(d => d.DeviceKind != TopologyDeviceKind.Wba))
                continue;

            var online = _wbaLastSeen.TryGetValue(sn, out var lastSeen) && now - lastSeen <= _staleAfter;
            foreach (var device in devices.Where(d => d.DeviceKind == TopologyDeviceKind.Wba))
                device.IsOnline = online;
        }
    }

    private void RecomputeAggregates()
    {
        // 设备区带（PD：通道最坏；WBA：在线性；未知 SN：按 Unknown 黄警示由 XAML 承担）
        foreach (var node in GraphNodes.Where(n => n.Kind == TopologyNodeKind.Device).Concat(UnplacedDevices))
        {
            node.Zone = TopologyProjection.DeviceZone(
                node.Channels.Select(c => c.Zone),
                node.IsOnline || node.DeviceKind == TopologyDeviceKind.Unknown);
            if (node.Zone != TopologyZone.Violation)
                node.IsFlashing = false;
        }

        // 边区带：通道源 = 通道区带；节点源 = 源节点区带
        foreach (var link in Links)
        {
            link.Zone = link.FromChip?.Zone ?? link.FromNode.Zone;
        }

        // 图元区带（Splitter/Station）：入边最坏优先，visited 防环（配置不应成环，防御性）
        var computed = new HashSet<TopologyNodeViewModel>();
        foreach (var node in GraphNodes.Where(n => n.Kind is TopologyNodeKind.Splitter or TopologyNodeKind.Station))
            ComputeGraphNodeZone(node, computed);

        // 机柜区带（物理视图聚合）+ 公共源指认（分光器多通道同超限 → 疑似公共源）
        foreach (var rack in RackNodes)
        {
            rack.Zone = TopologyProjection.WorstZone(rack.ContainedDevices.Select(d => d.Zone));
            if (rack.Zone != TopologyZone.Violation)
                rack.IsFlashing = false;

            var online = rack.ContainedDevices.Count(d => d.IsOnline);
            rack.SummaryText = _localization.GetFormat("Topology.RackSummary", online, rack.ContainedDevices.Count);
        }

        foreach (var splitter in GraphNodes.Where(n => n.Kind == TopologyNodeKind.Splitter))
        {
            var violatingChannelLinks = Links.Count(l =>
                ReferenceEquals(l.ToNode, splitter) && l.FromChip is { } c && c.Zone == TopologyZone.Violation);
            splitter.IsSuspectedCommonSource = violatingChannelLinks >= 2;
        }
    }

    private void ComputeGraphNodeZone(TopologyNodeViewModel node, HashSet<TopologyNodeViewModel> computed)
    {
        if (!computed.Add(node))
            return;

        // 分光器入边 = 通道源边；工位入边 = 通道源边或上游节点源边（上游先递归计算）
        foreach (var link in Links.Where(l => ReferenceEquals(l.ToNode, node)))
        {
            if (link.FromChip is null && !computed.Contains(link.FromNode))
                ComputeGraphNodeZone(link.FromNode, computed);
        }

        node.Zone = TopologyProjection.WorstZone(
            Links.Where(l => ReferenceEquals(l.ToNode, node)).Select(l => l.Zone));
    }

    private void StopAllFlashing()
    {
        _flashStopTimer.Stop();
        foreach (var chip in _chipMap.Values)
            chip.IsFlashing = false;
        foreach (var node in GraphNodes.Concat(UnplacedDevices).Concat(RackNodes))
            node.IsFlashing = false;
    }

    // ── 视图切换 / 下钻 / 布局重载 ──────────────────────────────

    /// <summary>机柜下钻：点击机房俯视中的机柜色块，右侧显示其槽位/设备/通道详情。</summary>
    [RelayCommand]
    private void SelectRack(TopologyNodeViewModel rack) => SelectedRack = rack;

    /// <summary>
    /// 重新加载布局：布局由独立设计器工具（tools/TopologyDesigner）编辑落盘后，
    /// 运行态无需重启即可热应用（复用 Rebuild 热重建路径，事件订阅不重复）。
    /// </summary>
    [RelayCommand]
    private async Task ReloadLayoutAsync()
    {
        try
        {
            var settings = await _configService.LoadTopologyAsync();

            // 防御：空节点配置（可能写盘途中读到）不重建，保留上一份好布局——绝不拿半途数据打乱当前视图
            if (settings.Nodes.Count == 0 && GraphNodes.Count > 0)
            {
                Log.Warning("ReloadLayout skipped: config has no nodes (possible mid-write), keeping last good layout");
                return;
            }

            Rebuild(settings);
            RefreshZones();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to reload topology layout (kept last good layout)");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _layoutWatcher?.Dispose();
        _layoutDebounce?.Stop();
        _acquisitionService.DataAcquired -= OnDataAcquired;
        _acquisitionService.WbaTelemetryAcquired -= OnWbaTelemetryAcquired;
        _acquisitionService.PdDeviceConnectionChanged -= OnPdDeviceConnectionChanged;
        _alarmService.AlarmRaised -= OnAlarmRaised;
        _alarmService.GlobalStatusChanged -= OnGlobalStatusChanged;
        WeakReferenceMessenger.Default.Unregister<FocusTopologyChannelMessage>(this);
        _flashStopTimer.Stop();
        _staleRefreshTimer.Stop();
    }
}
