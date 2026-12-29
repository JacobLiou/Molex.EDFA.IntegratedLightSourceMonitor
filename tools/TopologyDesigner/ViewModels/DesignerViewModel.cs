using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using TopologyDesigner.Contract;
using LightSourceMonitor.Services.Topology;

namespace TopologyDesigner.ViewModels;

/// <summary>
/// 编辑器节点（可变工作副本）。尺寸、机柜槽位和连线几何与主程序共用 TopologyLayoutEngine。
/// </summary>
public partial class DesignerNodeViewModel : ObservableObject
{
    private readonly Dictionary<string, int> _channelCountBySn;

    public DesignerNodeViewModel(Dictionary<string, int> channelCountBySn)
    {
        _channelCountBySn = channelCountBySn;
    }

    public string Id { get; init; } = "";

    [ObservableProperty] private TopologyNodeKind _kind;
    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _deviceSn = "";

    /// <summary>设备类型 Key（Pd/Wm/Wba/自定义；空 = 旧文件未标注）。</summary>
    [ObservableProperty] private string _deviceType = "";

    /// <summary>属性面板 SN 候选（按设备类型过滤：PD→PD 清单；WBA→WBA 清单；WM→单台身份；其余→全部）。</summary>
    [ObservableProperty] private List<string> _snCandidates = new();

    [ObservableProperty] private string _containerId = "";
    [ObservableProperty] private int _portCount;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isLinkSource;
    /// <summary>橡皮筋接线悬停的目标节点（绿色高亮）。</summary>
    [ObservableProperty] private bool _isLinkTarget;

    public string KindText => Kind.ToString();

    /// <summary>节点卡徽章：非设备 = 类别名；设备 = 类型短名（PD/WM/WBA/自定义 Key）。</summary>
    public string TypeBadge => Kind == TopologyNodeKind.Device
        ? DeviceTypeCatalog.ForKey(DeviceType).Badge
        : KindText;

    partial void OnKindChanged(TopologyNodeKind value)
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(TypeBadge));
    }

    partial void OnDeviceTypeChanged(string value)
    {
        OnPropertyChanged(nameof(TypeBadge));
    }

    /// <summary>设备通道数（高度估算；SN 变更时随通道表刷新）。</summary>
    [ObservableProperty] private int _channelCount;

    partial void OnDeviceSnChanged(string value)
    {
        // WPF ComboBox 双向绑定可能回写 null（空设备清单/自由输入场景）——防御
        ChannelCount = _channelCountBySn.TryGetValue((value ?? "").Trim(), out var count) ? count : 0;
        OnPropertyChanged(nameof(Height));
    }

    public double Width => TopologyLayoutEngine.NodeWidth((TopologyLayoutNodeKind)(int)Kind);

    public double Height => TopologyLayoutEngine.NodeHeight((TopologyLayoutNodeKind)(int)Kind, ChannelCount);

    // ── 机柜框（派生渲染几何）：框原点 = rack.X/Y（父容器坐标源），框 = 标题条 + 边距 + 子项槽位栈，由 VM.LayoutAllRacks 计算 ──

    [ObservableProperty] private double _frameX;
    [ObservableProperty] private double _frameY;
    [ObservableProperty] private double _frameW;
    [ObservableProperty] private double _frameH;
    [ObservableProperty] private int _containedCount;
    /// <summary>拖拽中设备悬停的候选机柜（包围框高亮预览）。</summary>
    [ObservableProperty] private bool _isDropTarget;

    /// <summary>设备中心点是否落在某矩形内（拖入归属判定）。</summary>
    public bool ContainsPoint(double px, double py) =>
        px >= FrameX && px < FrameX + FrameW && py >= FrameY && py < FrameY + FrameH;
}

/// <summary>
/// 编辑器光路边：端点 = 两端节点矩形的四边中点（连接锚点），自动取最优锚点对（线长最短）。
/// 平行连线（同节点对）按 PairOrdinal 依次取次优锚点对，避免完全重合。
/// </summary>
/// <summary>保存反馈类别：成功（轻量 toast）/ 校验失败 / IO 失败（模态弹框）。</summary>
public enum SaveFeedbackKind { Success, ValidationError, IOError }

/// <summary>待摆放设备条目（采集域有、拓扑未放）：PD/WBA 徽章 + SN。</summary>
public sealed class UnplacedDeviceEntry
{
    public string Sn { get; init; } = "";
    public string DeviceType { get; init; } = "";
    public string Badge => DeviceTypeCatalog.ForKey(DeviceType).Badge;
}

public partial class DesignerLinkViewModel : ObservableObject
{
    public DesignerNodeViewModel FromNode { get; init; } = null!;

    /// <summary>通道下标；-1 = 节点源（仅 tooltip 与持久化语义，不影响端点几何）。</summary>
    public int FromChannelIndex { get; init; } = -1;

    public DesignerNodeViewModel ToNode { get; init; } = null!;

    [ObservableProperty] private bool _isSelected;

    /// <summary>同节点对平行连线序号（0 = 最优锚点对，1+ 依次次优；由 VM 在 Links 变更时重分配）。</summary>
    [ObservableProperty] private int _pairOrdinal;

    partial void OnPairOrdinalChanged(int value) => OnPropertyChanged(string.Empty);

    /// <summary>节点移动时端点绑定全量刷新（级联通知由 Attach 挂接）。</summary>
    internal void Attach()
    {
        foreach (var node in new[] { FromNode, ToNode })
        {
            node.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(DesignerNodeViewModel.X) or nameof(DesignerNodeViewModel.Y))
                    OnPropertyChanged(string.Empty);
            };
        }
    }

    private static TopologyLayoutNode LayoutOf(DesignerNodeViewModel node) =>
        new(node.Id, node.X, node.Y, node.Width, node.Height);

    /// <summary>节点的四个连接锚点（四边中点）：左、右、上、下。</summary>
    internal static (double X, double Y)[] AnchorsOf(DesignerNodeViewModel node) =>
        TopologyLayoutEngine.GetAnchors(LayoutOf(node)).Select(point => (point.X, point.Y)).ToArray();

    private TopologyAnchorPair BestEnginePair =>
        TopologyLayoutEngine.BestAnchorPair(LayoutOf(FromNode), LayoutOf(ToNode), PairOrdinal);

    public double X1 => BestEnginePair.From.X;
    public double Y1 => BestEnginePair.From.Y;
    public double X2 => BestEnginePair.To.X;
    public double Y2 => BestEnginePair.To.Y;

    /// <summary>正交折线路由点：由运行态与设计器共享的几何引擎计算。</summary>
    public PointCollection RoutePoints => new(
        TopologyLayoutEngine.BuildOrthogonalRoute(BestEnginePair).Select(point => new Point(point.X, point.Y)));

    public string ToolTipText => FromChannelIndex >= 0
        ? $"{FromNode.DeviceSn} CH{FromChannelIndex + 1} → {ToNode.Label}"
        : $"{FromNode.Label} → {ToNode.Label}";
}

/// <summary>
/// 机房拓扑设计器主 ViewModel：对布局文件工作副本的增删改/拖动/连线，保存时校验 + 原子写盘。
/// 独立工具——只读写 JSON 文件，不连接任何硬件，不依赖主程序。
/// </summary>
public partial class DesignerViewModel : ObservableObject
{
    private const double GridSnap = 10;
    private const double CanvasMargin = 60;
    private const int SupportedSchemaVersion = 2;

    private readonly Dictionary<string, int> _channelCountBySn = new(StringComparer.OrdinalIgnoreCase);
    private DesignerNodeViewModel? _linkSourceNode;
    private int _linkSourceChannelIndex = -1;
    private int _nodeSeq;
    private bool _suppressDirty;

    // ── 撤销/重做（Memento：ExportSettings 即完整深拷贝快照）──
    // 捕获纪律：离散操作（增删/连线）操作前入栈前态；拖拽 BeginDrag 拍快照、EndDrag 仅在
    // 真的位移过才入栈（点击不产生空撤销步）；属性编辑按（节点,属性）事务合并连续击键。
    // _captureSuppressed：离散操作内部吞掉附随属性事件（一次操作 = 一步撤销）。
    private readonly Stack<TopologySettings> _undoStack = new();
    private readonly Stack<TopologySettings> _redoStack = new();
    private TopologySettings? _dragStartSnapshot;
    private bool _dragMoved;
    private bool _captureSuppressed;
    private DesignerNodeViewModel? _txnNode;
    private string? _txnProperty;

    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;

    /// <summary>智能参考线：当前激活的垂直参考线 X（null = 无）。拖拽对齐时由 SnapWithGuides 设置。</summary>
    [ObservableProperty] private double? _guideX;

    /// <summary>智能参考线：当前激活的水平参考线 Y（null = 无）。</summary>
    [ObservableProperty] private double? _guideY;

    /// <summary>自测断言用。</summary>
    internal int UndoDepth => _undoStack.Count;

    public ObservableCollection<DesignerNodeViewModel> Nodes { get; } = new();
    public ObservableCollection<DesignerLinkViewModel> Links { get; } = new();

    /// <summary>机柜层（画布底层渲染包围框，与设备层分离保证 z-order）。</summary>
    public ObservableCollection<DesignerNodeViewModel> RackNodes { get; } = new();

    /// <summary>设备层（Device/Splitter/Station——非机柜图元）。</summary>
    public ObservableCollection<DesignerNodeViewModel> FreeNodes { get; } = new();

    /// <summary>设备 SN 候选（属性面板下拉——从源头杜绝悬空引用；未加载设备清单时为空）。</summary>
    public List<string> DeviceSnCandidates { get; private set; } = new();

    /// <summary>元件面板：设备类型条目（内置 PD/WM/WBA + 文档中出现的自定义类型）。</summary>
    public ObservableCollection<DeviceTypeDescriptor> DeviceTypeEntries { get; } = new();

    /// <summary>属性面板：设备类型下拉候选（内置 + 自定义 + 空）。</summary>
    public ObservableCollection<string> DeviceTypeKeys { get; } = new();

    /// <summary>机柜归属候选（"" = 不归属任何机柜）。</summary>
    public ObservableCollection<string> RackCandidates { get; } = new();

    /// <summary>待摆放设备（采集域有而拓扑未放）：面板列出，拖出即摆。</summary>
    public ObservableCollection<UnplacedDeviceEntry> UnplacedDevices { get; } = new();

    /// <summary>待摆放摘要：未加载清单 / ✓ 全部已摆放 / N 台待摆放。</summary>
    public string UnplacedSummary => CurrentDirectory == TopologyDeviceDirectory.Empty
        ? "（未加载设备清单）"
        : UnplacedDevices.Count == 0 ? "✓ 全部设备已摆放" : $"{UnplacedDevices.Count} 台待摆放（拖出放置）";

    /// <summary>连线源选择面板：当前设备的通道列表（"CH{index+1}"）。</summary>
    public ObservableCollection<string> LinkCandidateChannels { get; } = new();

    [ObservableProperty] private string _siteName = "";
    [ObservableProperty] private string? _topologyFilePath;
    [ObservableProperty] private string? _driverSourcePath;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private DesignerNodeViewModel? _selectedNode;
    [ObservableProperty] private DesignerLinkViewModel? _selectedLink;

    /// <summary>多选集合（框选 / Ctrl 加选）。单选 SelectedNode 仍是属性面板对象（集合中最后点击者）。</summary>
    public ObservableCollection<DesignerNodeViewModel> SelectedNodes { get; } = new();

    /// <summary>对齐工具使能：≥2 个选中节点。</summary>
    public bool CanAlignSelection => SelectedNodes.Count >= 2;

    /// <summary>等距分布使能：≥3 个选中节点。</summary>
    public bool CanDistributeSelection => SelectedNodes.Count >= 3;

    /// <summary>统一选择入口：重置 IsSelected 视觉 + 单选指向集合末尾 + 对齐使能通知。</summary>
    public void SetSelection(IEnumerable<DesignerNodeViewModel> nodes)
    {
        foreach (var old in SelectedNodes)
            old.IsSelected = false;
        SelectedNodes.Clear();
        foreach (var node in nodes)
        {
            SelectedNodes.Add(node);
            node.IsSelected = true;
        }
        _syncingSelection = true;
        SelectedNode = SelectedNodes.LastOrDefault();
        _syncingSelection = false;
        OnPropertyChanged(nameof(CanAlignSelection));
        OnPropertyChanged(nameof(CanDistributeSelection));
    }

    /// <summary>单选（点选/添加/摆放等路径）。</summary>
    public void SelectSingle(DesignerNodeViewModel node) => SetSelection(new[] { node });

    /// <summary>Ctrl+点击：切换节点在多选集合中的成员资格。</summary>
    public void ToggleInSelection(DesignerNodeViewModel node)
    {
        if (SelectedNodes.Contains(node))
            SetSelection(SelectedNodes.Where(n => n != node));
        else
            SetSelection(SelectedNodes.Append(node));
    }

    // ── 框选（marquee）──
    [ObservableProperty] private bool _isMarqueeActive;
    [ObservableProperty] private double _marqueeX;
    [ObservableProperty] private double _marqueeY;
    [ObservableProperty] private double _marqueeW;
    [ObservableProperty] private double _marqueeH;
    private double _marqueeStartX;
    private double _marqueeStartY;

    public void BeginMarquee(double x, double y)
    {
        IsMarqueeActive = true;
        _marqueeStartX = x;
        _marqueeStartY = y;
        MarqueeX = x;
        MarqueeY = y;
        MarqueeW = 0;
        MarqueeH = 0;
    }

    public void UpdateMarquee(double x, double y)
    {
        if (!IsMarqueeActive)
            return;
        MarqueeX = Math.Min(x, _marqueeStartX);
        MarqueeY = Math.Min(y, _marqueeStartY);
        MarqueeW = Math.Abs(x - _marqueeStartX);
        MarqueeH = Math.Abs(y - _marqueeStartY);
    }

    public void EndMarquee(double x, double y)
    {
        if (!IsMarqueeActive)
            return;
        UpdateMarquee(x, y);
        IsMarqueeActive = false;
        var hits = Nodes.Where(n => RectsOverlapArea(
                n.Kind == TopologyNodeKind.Rack ? (n.FrameX, n.FrameY, n.FrameW, n.FrameH) : (n.X, n.Y, n.Width, n.Height),
                (MarqueeX, MarqueeY, MarqueeW, MarqueeH)))
            .ToList();
        SetSelection(hits);
    }

    private static bool RectsOverlapArea((double X, double Y, double W, double H) a, (double X, double Y, double W, double H) b) =>
        a.X < b.X + b.W && a.X + a.W > b.X && a.Y < b.Y + b.H && a.Y + a.H > b.Y;
    [ObservableProperty] private bool _isLinkMode;

    // ── 橡皮筋接线（Node-RED 式：按住锚点拖出预览线，落点成线）──
    [ObservableProperty] private bool _isWireDragging;
    [ObservableProperty] private double _wireX1;
    [ObservableProperty] private double _wireY1;
    [ObservableProperty] private double _wireX2;
    [ObservableProperty] private double _wireY2;
    private DesignerNodeViewModel? _wireSourceNode;
    /// <summary>设备源：落点目标（待底部通道选择后成线）。</summary>
    private DesignerNodeViewModel? _pendingWireTarget;

    [ObservableProperty] private bool _isChooseChannelVisible;
    [ObservableProperty] private string _linkHint = "";
    [ObservableProperty] private string _statusText = "就绪";
    [ObservableProperty] private string _validationSummary = "";
    [ObservableProperty] private bool _hasValidationErrors;
    [ObservableProperty] private bool _hasValidationIssues;
    [ObservableProperty] private string _validationIssueSummary = "校验问题（0）";
    [ObservableProperty] private DesignerValidationIssueFilter _validationIssueFilter;
    public ObservableCollection<DesignerValidationIssue> ValidationIssues { get; } = new();
    public ObservableCollection<DesignerValidationIssue> FilteredValidationIssues { get; } = new();
    [ObservableProperty] private double _graphWidth = 800;
    [ObservableProperty] private double _graphHeight = 600;

    /// <summary>画布缩放（视图态，不写入布局文件）：滚轮以鼠标位置为中心缩放。</summary>
    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] private double _zoomCenterX;
    [ObservableProperty] private double _zoomCenterY;

    /// <summary>底图（机房照片描摹）：显示用绝对路径（空 = 无底图）。</summary>
    [ObservableProperty] private string _backgroundImagePath = "";

    /// <summary>底图不透明度（0–1，默认 0.35，持久化）。</summary>
    [ObservableProperty] private double _backgroundOpacity = 0.35;

    /// <summary>底图存储路径（相对布局目录或绝对；导出时写回）。</summary>
    private string _backgroundImageStored = "";

    /// <summary>设置底图（文件选择由窗口完成）：相对布局目录的路径存相对（可移植），一步可撤销。</summary>
    public void SetBackground(string imagePath)
    {
        PushUndo();
        _backgroundImageStored = imagePath;
        ApplyBackgroundPath();
        MarkDirty();
    }

    public void ClearBackground()
    {
        if (_backgroundImageStored.Length == 0 && BackgroundImagePath.Length == 0)
            return;
        PushUndo();
        _backgroundImageStored = "";
        BackgroundImagePath = "";
        MarkDirty();
    }

    /// <summary>按当前布局文件目录解析存储路径为显示用绝对路径（文件缺失则提示并隐藏底图）。</summary>
    private void ApplyBackgroundPath()
    {
        if (string.IsNullOrWhiteSpace(_backgroundImageStored))
        {
            BackgroundImagePath = "";
            return;
        }
        var full = Path.IsPathRooted(_backgroundImageStored)
            ? _backgroundImageStored
            : Path.GetFullPath(Path.Combine(
                TopologyFilePath is null ? Environment.CurrentDirectory : Path.GetDirectoryName(Path.GetFullPath(TopologyFilePath))!,
                _backgroundImageStored));
        BackgroundImagePath = File.Exists(full) ? full : "";
        if (!File.Exists(full))
            StatusText = $"底图文件不存在：{full}";
    }

    /// <summary>以指定画布点为缩放中心，按倍率缩放（夹紧 0.25x–4x）。</summary>
    public void ZoomAt(double factor, double centerX, double centerY)
    {
        var newZoom = Math.Clamp(Zoom * factor, 0.25, 4.0);
        if (Math.Abs(newZoom - Zoom) < 0.0001)
            return;
        ZoomCenterX = centerX;
        ZoomCenterY = centerY;
        Zoom = newZoom;
    }

    public DesignerViewModel()
    {
        Nodes.CollectionChanged += (_, _) =>
        {
            SyncNodeLayers();
            RecomputeCanvasExtent();
            MarkDirty();
            RefreshDeviceTypePalette();
            RefreshUnplacedDevices();
        };
        Links.CollectionChanged += (_, _) => { RecomputeCanvasExtent(); MarkDirty(); RefreshLinkPairOrdinals(); };
        RefreshRackCandidates();
        RefreshDeviceTypePalette();
        RefreshValidation();
    }

    // ── 节点分层（机柜包围框在底层，设备/分光器/工位在上层）──

    /// <summary>加载（ApplySettings）期间挂起布局：逐个 Add 触发的中途落座会破坏文件里的原始 Y 序。</summary>
    private bool _suspendLayout;

    private void SyncNodeLayers()
    {
        RackNodes.Clear();
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            RackNodes.Add(rack);
        FreeNodes.Clear();
        foreach (var node in Nodes.Where(n => n.Kind != TopologyNodeKind.Rack))
            FreeNodes.Add(node);
        if (!_suspendLayout)
            LayoutAllRacks();
    }

    // ── 机柜 = 父容器（槽位布局模型）─────────────────────────
    // 机柜是坐标源（rack.X/Y = 框原点，持久化），成员设备按 Y 序纵向落座其中
    // （真实机柜 = U 槽位：设备左对齐，间距 RackChildGap，网格对齐）：
    // - 拖入自动适配 = 松手全量落座：新成员按 Y 序插入正确槽位，框随内容生长
    // - 拖拽调序 = 机柜内拖动改变 Y 序，其余成员实时让位（空槽 = 落点预览），松手落座
    // - 自动校准 = 打开文档 / 任何拖拽结束后全量落座（位置永久整洁，无需手动整理）
    // - 拖拽中被拖设备"占槽不落座"：框含其预定槽（其余成员围绕让位），但其渲染位置跟随鼠标。
    //   框尺寸只依赖成员集（拖拽中恒定不呼吸）；机柜内挪动不误释放（框 ≠ 鼠标位置，
    //   §19 的"框跟随鼠标"循环依赖不会复发）；拖出 = 中心离开全成员框。
    // 数据模型不变：ContainerId 仍是唯一事实源，v2 契约兼容（成员坐标持久化为落座后的绝对坐标）。

    /// <summary>正在拖拽的节点（拖拽期间"占槽不落座"，见上方注释）。</summary>
    private DesignerNodeViewModel? _draggedNode;

    private bool _refreshingFrames;

    private void LayoutAllRacks()
    {
        if (_refreshingFrames)
            return;
        _refreshingFrames = true;
        try
        {
            var draggedDevice = _draggedNode is { Kind: TopologyNodeKind.Device } d ? d : null;
            foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
                LayoutRack(rack, draggedDevice);
        }
        finally
        {
            _refreshingFrames = false;
        }
    }

    /// <summary>
    /// 单个机柜落座：全部成员按 Y 序纵向堆叠；框 = 标题条 + 边距 + 栈几何。
    /// 被拖设备参与排序与框几何（其预定槽 = 其余成员让位后的空位）但 X/Y 不被赋值（跟随鼠标）。
    /// </summary>
    private void LayoutRack(DesignerNodeViewModel rack, DesignerNodeViewModel? draggedDevice)
    {
        var members = Nodes
            .Where(n => n.Kind == TopologyNodeKind.Device
                && string.Equals(n.ContainerId, rack.Id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Y).ThenBy(n => n.X)
            .ToList();
        var layout = TopologyLayoutEngine.LayoutRack(rack.Id, rack.X, rack.Y,
            members.Select(member => new TopologyLayoutNode(member.Id, member.X, member.Y, member.Width, member.Height)).ToList());

        rack.ContainedCount = members.Count;
        rack.FrameX = layout.FrameX;
        rack.FrameY = layout.FrameY;
        rack.FrameW = layout.FrameW;
        rack.FrameH = layout.FrameH;
        foreach (var child in members)
        {
            if (child == draggedDevice) continue; // 拖拽中：占槽不落座（渲染跟随鼠标，松手落座）
            var position = layout.Positions[child.Id];
            child.X = position.X;
            child.Y = position.Y;
        }
    }

    /// <summary>设备拖拽中/结束时按中心点判定归属：在机柜框内 → ContainerId=该机柜；否则清除。</summary>
    private void UpdateMembershipByPosition(DesignerNodeViewModel device)
    {
        var cx = device.X + device.Width / 2;
        var cy = device.Y + device.Height / 2;
        var hit = Nodes.FirstOrDefault(r => r.Kind == TopologyNodeKind.Rack && r.ContainsPoint(cx, cy));

        // 拖入机柜高亮（此前 IsDropTarget 只在 XAML 里写了样式从未被赋值——死代码接活）
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            rack.IsDropTarget = ReferenceEquals(rack, hit);

        var newContainer = hit?.Id ?? "";
        if (!string.Equals(device.ContainerId, newContainer, StringComparison.OrdinalIgnoreCase))
            device.ContainerId = newContainer; // 触发校验刷新 + 框架重算（OnNodePropertyChanged）
        else
            LayoutAllRacks();
    }

    // ── 文件工作流 ─────────────────────────────────────────────

    [RelayCommand]
    private void New()
    {
        if (!ConfirmDiscardUnsaved())
            return;

        _suppressDirty = true;
        Nodes.Clear();
        Links.Clear();
        ClearLinkState();
        _nodeSeq = 0;
        SiteName = "";
        TopologyFilePath = null;
        IsDirty = false;
        _suppressDirty = false;
        SetSelection(System.Linq.Enumerable.Empty<DesignerNodeViewModel>());
        SelectedLink = null;
        RefreshRackCandidates();
        RecomputeCanvasExtent();
        RefreshValidation();
        ClearUndoHistory(); // 新文档 = 新历史
        StatusText = "新文档";
    }

    [RelayCommand]
    private void Open()
    {
        if (!ConfirmDiscardUnsaved())
            return;

        var dialog = new OpenFileDialog
        {
            Title = "打开拓扑布局文件",
            Filter = "拓扑布局 (*.json)|*.json|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog() != true)
            return;

        OpenFile(dialog.FileName);
    }

    /// <summary>启动参数直开路径用。</summary>
    public void OpenFile(string path)
    {
        try
        {
            var settings = TopologyJson.Load(path);

            // schema 版本自检（防漂移契约：比本工具支持的版本新时明确警告，避免静默降级保存丢信息）
            var versionWarning = settings.Version > SupportedSchemaVersion
                ? $"⚠ 配置版本 v{settings.Version} 高于本工具支持的 v{SupportedSchemaVersion}（可能来自更新的主程序），保存可能丢失新增字段"
                : "";

            var directory = TopologyDeviceDirectory.Discover(path);
            ApplySettings(settings, directory, path);
            ClearUndoHistory(); // 打开文档 = 新历史
            StatusText = versionWarning != "" ? versionWarning : $"已打开 {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusText = $"打开失败：{ex.Message}";
        }
    }

    private void ApplySettings(TopologySettings settings, TopologyDeviceDirectory directory, string? path)
    {
        _suppressDirty = true;

        ApplyDirectory(directory);

        Nodes.Clear();
        Links.Clear();
        ClearLinkState();
        _nodeSeq = 0;
        SiteName = settings.SiteName;
        TopologyFilePath = path;
        _backgroundImageStored = settings.BackgroundImage ?? "";
        BackgroundOpacity = settings.BackgroundOpacity > 0 ? settings.BackgroundOpacity : 0.35;
        ApplyBackgroundPath();

        // 挂起中途布局：逐个 Add 触发的落座会把先加载的成员挪到槽 0，
        // 破坏文件里的原始 Y 序（成员顺序 = 撤销重放/打开保真的关键）
        _suspendLayout = true;
        try
        {
            foreach (var node in settings.Nodes)
            {
                var vm = new DesignerNodeViewModel(_channelCountBySn)
                {
                    Id = string.IsNullOrWhiteSpace(node.Id) ? NextNodeId(node.Kind) : node.Id,
                    Kind = node.Kind,
                    X = node.X,
                    Y = node.Y,
                    Label = node.Label,
                    DeviceSn = node.DeviceSn ?? "",
                    DeviceType = node.DeviceType ?? "",
                    ContainerId = node.ContainerId,
                    PortCount = node.PortCount,
                    ChannelCount = _channelCountBySn.TryGetValue(node.DeviceSn ?? "", out var count) ? count : 0
                };

                // 旧文件无 deviceType：从设备清单推导（Pd/Wba），与主程序运行态判定同源
                if (vm.Kind == TopologyNodeKind.Device && string.IsNullOrWhiteSpace(vm.DeviceType))
                {
                    var sn = (node.DeviceSn ?? "").Trim();
                    if (CurrentDirectory.PdSns.Contains(sn, StringComparer.OrdinalIgnoreCase))
                        vm.DeviceType = "Pd";
                    else if (CurrentDirectory.WbaSns.Contains(sn, StringComparer.OrdinalIgnoreCase))
                        vm.DeviceType = "Wba";
                }

                UpdateSnCandidates(vm);
                vm.PropertyChanged += OnNodePropertyChanged;
                Nodes.Add(vm);
            }
        }
        finally
        {
            _suspendLayout = false;
        }
        LayoutAllRacks(); // 全部节点就位后单次落座（Y 序 = 文件原序）

        var nodeById = Nodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var link in settings.Links)
        {
            DesignerNodeViewModel? fromNode = null;
            DesignerNodeViewModel? toNode = null;

            if (!string.IsNullOrWhiteSpace(link.FromDeviceSn))
                fromNode = Nodes.FirstOrDefault(n => n.Kind == TopologyNodeKind.Device
                    && string.Equals(n.DeviceSn, link.FromDeviceSn, StringComparison.OrdinalIgnoreCase));
            if (fromNode is null && !string.IsNullOrWhiteSpace(link.FromNodeId))
                nodeById.TryGetValue(link.FromNodeId, out fromNode);

            if (!string.IsNullOrWhiteSpace(link.ToNodeId))
                nodeById.TryGetValue(link.ToNodeId, out toNode);

            if (fromNode is null || toNode is null)
                continue;

            var linkVm = new DesignerLinkViewModel
            {
                FromNode = fromNode,
                FromChannelIndex = string.IsNullOrWhiteSpace(link.FromDeviceSn) ? -1 : link.FromChannelIndex,
                ToNode = toNode
            };
            linkVm.Attach();
            Links.Add(linkVm);
        }

        SetSelection(System.Linq.Enumerable.Empty<DesignerNodeViewModel>());
        SelectedLink = null;
        IsDirty = false;
        _suppressDirty = false;
        RefreshRackCandidates();
        RecomputeCanvasExtent();
        RefreshValidation();
    }

    /// <summary>加载/更换设备清单（SN 候选 + 通道数 + 校验依据）。</summary>
    private void ApplyDirectory(TopologyDeviceDirectory directory)
    {
        CurrentDirectory = directory;

        DeviceSnCandidates = directory.PdSns.Concat(directory.WbaSns)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _channelCountBySn.Clear();
        foreach (var pair in directory.ChannelCountBySn)
            _channelCountBySn[pair.Key] = pair.Value;

        DriverSourcePath = directory.SourcePath;

        // 已摆放设备的通道数随新清单刷新（高度估算）+ SN 候选按类型重过滤
        foreach (var node in Nodes.Where(n => n.Kind == TopologyNodeKind.Device))
        {
            node.ChannelCount = _channelCountBySn.TryGetValue(node.DeviceSn, out var count) ? count : 0;
            UpdateSnCandidates(node);
        }
        RefreshUnplacedDevices();
    }

    [RelayCommand]
    private void LoadDriver()
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开设备清单（DriverConfig.json 或 appsettings.json）",
            Filter = "设备清单 (*.json)|*.json|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog() != true)
            return;

        var path = dialog.FileName;
        var directory = path.EndsWith("DriverConfig.json", StringComparison.OrdinalIgnoreCase)
            ? TopologyDeviceDirectory.Load(path, null)
            : TopologyDeviceDirectory.Load(null, path);

        if (directory == TopologyDeviceDirectory.Empty)
        {
            StatusText = "设备清单解析失败（未识别出设备）";
            return;
        }

        ApplyDirectory(directory);
        RefreshValidation();
        StatusText = $"设备清单已加载：{Path.GetFileName(path)}（PD {directory.PdSns.Count} + WBA {directory.WbaSns.Count}）";
    }

    [RelayCommand]
    private void Save()
    {
        if (TopologyFilePath is null)
        {
            SaveAs();
            return;
        }
        SaveToFile(TopologyFilePath);
    }

    [RelayCommand]
    private void SaveAs()
    {
        var dialog = new SaveFileDialog
        {
            Title = "拓扑布局另存为",
            Filter = "拓扑布局 (*.json)|*.json",
            FileName = "TopologyConfig.json"
        };
        if (dialog.ShowDialog() != true)
            return;

        SaveToFile(dialog.FileName);
    }

    /// <summary>保存反馈事件（成功 toast / 失败模态弹框，由 MainWindow 订阅呈现）。</summary>
    public event Action<string, SaveFeedbackKind>? SaveFeedback;

    private void SaveToFile(string path)
    {
        var settings = ExportSettings();
        var validation = settings.Validate(CurrentDirectory);
        if (!validation.IsValid)
        {
            RefreshValidation();
            StatusText = "校验未通过，保存被阻止";
            SaveFeedback?.Invoke($"校验未通过，无法保存：\n{ValidationSummary}", SaveFeedbackKind.ValidationError);
            return;
        }

        try
        {
            // 底图路径：位于保存目录内则存相对（布局可移植），目录外保留绝对路径
            if (Path.IsPathRooted(settings.BackgroundImage))
            {
                var targetDir = Path.GetDirectoryName(Path.GetFullPath(path))!;
                var full = Path.GetFullPath(settings.BackgroundImage);
                if (full.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase))
                    settings.BackgroundImage = Path.GetRelativePath(targetDir, full);
                _backgroundImageStored = settings.BackgroundImage;
                ApplyBackgroundPath();
            }

            TopologyJson.Save(path, settings);
            TopologyFilePath = path;
            IsDirty = false;
            StatusText = $"已保存 {Path.GetFileName(path)}（节点 {settings.Nodes.Count}，连线 {settings.Links.Count}）";
            SaveFeedback?.Invoke(StatusText, SaveFeedbackKind.Success);
        }
        catch (Exception ex)
        {
            StatusText = $"保存失败：{ex.Message}";
            SaveFeedback?.Invoke(StatusText, SaveFeedbackKind.IOError);
        }
    }

    /// <summary>当前设备清单快照（校验用；未加载则为空目录——SN 引用只降级为警告）。</summary>
    private TopologyDeviceDirectory CurrentDirectory { get; set; } = TopologyDeviceDirectory.Empty;

    public TopologySettings ExportSettings() => new()
    {
        Version = 2,
        SiteName = SiteName.Trim(),
        BackgroundImage = _backgroundImageStored,
        BackgroundOpacity = BackgroundOpacity,
        Nodes = Nodes.Select(n => new TopologyNodeSettings
        {
            Id = n.Id,
            Kind = n.Kind,
            X = n.X,
            Y = n.Y,
            Label = n.Label ?? "",
            DeviceSn = n.DeviceSn?.Trim() ?? "",
            DeviceType = n.DeviceType?.Trim() ?? "",
            ContainerId = n.ContainerId?.Trim() ?? "",
            PortCount = n.PortCount
        }).ToList(),
        Links = Links.Select(l => new TopologyLinkSettings
        {
            FromDeviceSn = l.FromChannelIndex >= 0 ? l.FromNode.DeviceSn?.Trim() ?? "" : "",
            FromChannelIndex = Math.Max(0, l.FromChannelIndex),
            FromNodeId = l.FromChannelIndex >= 0 ? "" : l.FromNode.Id,
            ToNodeId = l.ToNode.Id
        }).ToList()
    };

    private bool ConfirmDiscardUnsaved()
    {
        if (!IsDirty)
            return true;
        var result = System.Windows.MessageBox.Show(
            "当前布局有未保存的修改，丢弃并继续？", "未保存的修改",
            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        return result == System.Windows.MessageBoxResult.Yes;
    }

    // ── 撤销 / 重做 ────────────────────────────────────────────

    private void CloseEditTransaction()
    {
        _txnNode = null;
        _txnProperty = null;
    }

    /// <summary>离散操作前调用：前态入栈 + 清重做栈（同时结束当前属性编辑事务）。</summary>
    private void PushUndo()
    {
        if (_suppressDirty || _captureSuppressed)
            return;
        CloseEditTransaction();
        _undoStack.Push(ExportSettings());
        _redoStack.Clear();
        CapUndoStack();
        CanUndo = true;
        CanRedo = false;
    }

    /// <summary>属性编辑捕获：同一（节点,属性）的连续击键合并为一步；换属性/换节点开新事务。</summary>
    private void RecordPropertyEdit(DesignerNodeViewModel? node, string property)
    {
        if (_suppressDirty || _captureSuppressed)
            return;
        if (_txnNode == node && _txnProperty == property)
            return;
        PushUndo(); // 新事务：前态（含此前编辑的已生效状态）入栈
        _txnNode = node;
        _txnProperty = property;
    }

    private void CapUndoStack()
    {
        const int cap = 200;
        if (_undoStack.Count <= cap)
            return;
        var items = _undoStack.ToArray(); // top = 最新
        _undoStack.Clear();
        for (var i = cap - 1; i >= 0; i--)
            _undoStack.Push(items[i]);
    }

    [RelayCommand]
    private void Undo()
    {
        if (_undoStack.Count == 0)
            return;
        CloseEditTransaction();
        _redoStack.Push(ExportSettings());
        Restore(_undoStack.Pop());
        CanUndo = _undoStack.Count > 0;
        CanRedo = true;
        StatusText = "已撤销";
    }

    [RelayCommand]
    private void Redo()
    {
        if (_redoStack.Count == 0)
            return;
        CloseEditTransaction();
        _undoStack.Push(ExportSettings());
        Restore(_redoStack.Pop());
        CanUndo = true;
        CanRedo = _redoStack.Count > 0;
        StatusText = "已重做";
    }

    private void Restore(TopologySettings snapshot)
    {
        // ApplySettings 全程 _suppressDirty：不会误捕获；文件路径保持，工作副本标记为脏
        ApplySettings(snapshot, CurrentDirectory, TopologyFilePath);
        IsDirty = true;
    }

    private void ClearUndoHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _dragStartSnapshot = null;
        CanUndo = false;
        CanRedo = false;
        CloseEditTransaction();
    }

    // ── 画布 / 校验 / 脏标记 ──────────────────────────────────

    private void MarkDirty()
    {
        if (!_suppressDirty)
            IsDirty = true;
    }

    partial void OnSiteNameChanged(string value)
    {
        RecordPropertyEdit(null, nameof(SiteName));
        MarkDirty();
    }

    /// <summary>同节点对的平行连线按集合顺序分配 0..n 序号（连线端点取第 n 优锚点对，避免重合）。</summary>
    private void RefreshLinkPairOrdinals()
    {
        foreach (var group in Links.GroupBy(l => (l.FromNode, l.ToNode)))
        {
            var ordinal = 0;
            foreach (var link in group)
                link.PairOrdinal = ordinal++;
        }
    }

    private void RecomputeCanvasExtent()
    {
        var rackExtent = RackNodes.Count == 0
            ? 0
            : RackNodes.Max(r => Math.Max(r.FrameX + r.FrameW, r.X + r.Width));
        var rackExtentY = RackNodes.Count == 0
            ? 0
            : RackNodes.Max(r => Math.Max(r.FrameY + r.FrameH, r.Y + r.Height));
        var nodeExtent = Nodes.Count == 0 ? 0 : Nodes.Max(n => n.X + n.Width);
        var nodeExtentY = Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Y + n.Height);
        GraphWidth = Math.Max(800, Math.Max(rackExtent, nodeExtent) + CanvasMargin);
        GraphHeight = Math.Max(600, Math.Max(rackExtentY, nodeExtentY) + CanvasMargin);
    }

    /// <summary>校验短文本（工具栏紧凑指示；全文在 ValidationSummary 供 tooltip）。</summary>
    [ObservableProperty] private string _validationShortText = "✓";

    private void RefreshValidation()
    {
        var result = ExportSettings().Validate(CurrentDirectory);
        var issues = result.Issues.Select(DesignerValidationIssue.FromContract).ToList();
        issues.AddRange(BuildDomainValidationIssues());
        ValidationIssues.Clear();
        foreach (var issue in issues
                     .OrderBy(i => i.Severity == DesignerIssueSeverity.Error ? 0 : 1)
                     .ThenBy(i => i.Message, StringComparer.OrdinalIgnoreCase))
        {
            ValidationIssues.Add(issue);
        }

        var errorCount = ValidationIssues.Count(i => i.Severity == DesignerIssueSeverity.Error);
        var warningCount = ValidationIssues.Count - errorCount;
        HasValidationErrors = errorCount > 0;
        HasValidationIssues = ValidationIssues.Count > 0;
        ValidationIssueSummary = $"校验问题（{errorCount} 错误 / {warningCount} 提示）";
        ValidationSummary = ValidationIssues.Count == 0
            ? "✓"
            : string.Join("; ", ValidationIssues.Take(3).Select(i => i.Message))
              + (ValidationIssues.Count > 3 ? " …" : "");
        ValidationShortText = errorCount > 0 ? $"✗ {errorCount} 错误"
            : warningCount > 0 ? $"⚠ {warningCount} 提示" : "✓";
        ApplyValidationIssueFilter();
    }

    partial void OnValidationIssueFilterChanged(DesignerValidationIssueFilter value) => ApplyValidationIssueFilter();

    private void ApplyValidationIssueFilter()
    {
        FilteredValidationIssues.Clear();
        foreach (var issue in ValidationIssues.Where(i => ValidationIssueFilter switch
        {
            DesignerValidationIssueFilter.Errors => i.Severity == DesignerIssueSeverity.Error,
            DesignerValidationIssueFilter.Warnings => i.Severity == DesignerIssueSeverity.Warning,
            _ => true
        }))
        {
            FilteredValidationIssues.Add(issue);
        }
    }

    private List<DesignerValidationIssue> BuildDomainValidationIssues()
    {
        var issues = new List<DesignerValidationIssue>();
        foreach (var splitter in Nodes.Where(n => n.Kind == TopologyNodeKind.Splitter))
        {
            if (!Links.Any(l => l.ToNode == splitter))
                issues.Add(DesignerValidationIssue.Warning($"分光器「{DisplayNode(splitter)}」没有输入", splitter.Id));
            if (!Links.Any(l => l.FromNode == splitter))
                issues.Add(DesignerValidationIssue.Warning($"分光器「{DisplayNode(splitter)}」没有输出", splitter.Id));
        }

        foreach (var station in Nodes.Where(n => n.Kind == TopologyNodeKind.Station))
        {
            if (!Links.Any(l => l.ToNode == station))
                issues.Add(DesignerValidationIssue.Warning($"工位「{DisplayNode(station)}」没有上游", station.Id));
        }

        foreach (var device in Nodes.Where(n => n.Kind == TopologyNodeKind.Device && n.ChannelCount > 0))
        {
            if (!Links.Any(l => l.FromNode == device || l.ToNode == device))
            {
                issues.Add(DesignerValidationIssue.Warning(
                    $"PD「{DisplayNode(device)}」已摆放但没有任何光路连接", device.Id, deviceSn: device.DeviceSn));
                continue;
            }

            for (var channel = 0; channel < device.ChannelCount; channel++)
            {
                var outgoing = Links.Where(l => l.FromNode == device && l.FromChannelIndex == channel).ToList();
                if (outgoing.Count == 0)
                {
                    issues.Add(DesignerValidationIssue.Warning(
                        $"{device.DeviceSn} CH{channel + 1} 未接入任何光路", device.Id, deviceSn: device.DeviceSn));
                    continue;
                }
                var targetCount = outgoing.Select(l => l.ToNode.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if (targetCount > 1)
                {
                    issues.Add(DesignerValidationIssue.Warning(
                        $"{device.DeviceSn} CH{channel + 1} 存在 {targetCount} 个不同下游", device.Id, deviceSn: device.DeviceSn));
                }
            }
        }

        issues.AddRange(BuildCycleValidationIssues());
        return issues;
    }

    private List<DesignerValidationIssue> BuildCycleValidationIssues()
    {
        var issues = new List<DesignerValidationIssue>();
        var adjacency = new Dictionary<DesignerNodeViewModel, List<(DesignerNodeViewModel Next, int LinkIndex)>>();
        for (var i = 0; i < Links.Count; i++)
        {
            var link = Links[i];
            if (!adjacency.TryGetValue(link.FromNode, out var edges))
                adjacency[link.FromNode] = edges = new List<(DesignerNodeViewModel, int)>();
            edges.Add((link.ToNode, i));
        }

        var state = new Dictionary<DesignerNodeViewModel, int>();
        var path = new List<DesignerNodeViewModel>();
        var cycleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(DesignerNodeViewModel node)
        {
            state[node] = 1;
            path.Add(node);
            if (adjacency.TryGetValue(node, out var edges))
            {
                foreach (var edge in edges)
                {
                    if (ReferenceEquals(edge.Next, node))
                        continue;
                    var color = state.GetValueOrDefault(edge.Next);
                    if (color == 1)
                    {
                        var start = path.IndexOf(edge.Next);
                        if (start < 0)
                            continue;
                        var cycle = path.Skip(start).ToList();
                        if (!cycleKeys.Add(CycleKey(cycle)))
                            continue;
                        var text = string.Join(" → ", cycle.Select(DisplayNode).Append(DisplayNode(edge.Next)));
                        issues.Add(DesignerValidationIssue.Warning(
                            $"光路存在循环：{text}", edge.Next.Id, edge.LinkIndex));
                        continue;
                    }
                    if (color == 0)
                        Visit(edge.Next);
                }
            }
            path.RemoveAt(path.Count - 1);
            state[node] = 2;
        }

        foreach (var node in Nodes)
        {
            if (state.GetValueOrDefault(node) == 0)
                Visit(node);
        }
        return issues;
    }

    private static string CycleKey(IReadOnlyList<DesignerNodeViewModel> cycle)
    {
        var ids = cycle.Select(n => n.Id).ToList();
        var minimum = ids.Min(StringComparer.OrdinalIgnoreCase) ?? "";
        var start = ids.IndexOf(minimum);
        return string.Join("→", ids.Skip(start).Concat(ids.Take(start)));
    }

    private static string DisplayNode(DesignerNodeViewModel node) =>
        string.IsNullOrWhiteSpace(node.Label) ? node.Id : node.Label;

    public (DesignerNodeViewModel? Node, DesignerLinkViewModel? Link) LocateValidationIssue(DesignerValidationIssue issue)
    {
        if (issue.LinkIndex is int linkIndex && linkIndex >= 0 && linkIndex < Links.Count)
        {
            var link = Links[linkIndex];
            SelectedLink = link;
            SetSelection(Array.Empty<DesignerNodeViewModel>());
            return (null, link);
        }
        if (!string.IsNullOrWhiteSpace(issue.NodeId))
        {
            var node = Nodes.FirstOrDefault(n => string.Equals(n.Id, issue.NodeId, StringComparison.OrdinalIgnoreCase));
            if (node is not null)
            {
                SelectSingle(node);
                SelectedLink = null;
                return (node, null);
            }
        }
        if (!string.IsNullOrWhiteSpace(issue.DeviceSn))
            StatusText = $"设备 {issue.DeviceSn} 位于待摆放设备面板";
        return (null, null);
    }

    // ── 键盘微调 / 复制 ────────────────────────────────────────────

    /// <summary>方向键微调：按网格步长移动；同节点连续微调合并为一步撤销（Nudge 事务）。
    /// 设备微调后按中心点重判归属（与拖拽一致）；机柜微调 = 组移动（子项由落座跟随）。</summary>
    public void NudgeNode(DesignerNodeViewModel node, double dx, double dy)
    {
        RecordPropertyEdit(node, "Nudge");
        node.X = Math.Max(0, Snap(node.X + dx));
        node.Y = Math.Max(0, Snap(node.Y + dy));
        if (node.Kind == TopologyNodeKind.Device)
            UpdateMembershipByPosition(node);
        ClearDropTargets();
        LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    /// <summary>复制节点（Ctrl+D / 右键）：偏移 +20,+20；设备副本清空 SN（防重复占位校验错误），
    /// 机柜复制为空机柜（不含子项）；Label 加"副本"后缀；一步可撤销。</summary>
    public void DuplicateNode(DesignerNodeViewModel source)
    {
        PushUndo();
        _captureSuppressed = true;
        try
        {
            var node = new DesignerNodeViewModel(_channelCountBySn)
            {
                Id = NextNodeId(source.Kind),
                Kind = source.Kind,
                DeviceType = source.DeviceType,
                DeviceSn = source.Kind == TopologyNodeKind.Device ? "" : source.DeviceSn,
                Label = source.Label + " 副本",
                X = Snap(source.X + 20),
                Y = Snap(source.Y + 20),
                PortCount = source.PortCount
            };
            node.PropertyChanged += OnNodePropertyChanged;
            Nodes.Add(node);
            UpdateSnCandidates(node);
            SelectSingle(node);
            SelectedLink = null;
            RefreshRackCandidates();
            RefreshValidation();
            StatusText = source.Kind == TopologyNodeKind.Device ? "已复制（请分配新的 SN）" : "已复制";
        }
        finally { _captureSuppressed = false; }
    }

    // ── 对齐 / 分布（多选工具，作用集同组移动排除规则）─────────────

    [RelayCommand]
    private void AlignLeft()
    {
        if (!CanAlignSelection)
            return;
        PushUndo();
        var set = GetMoveSet(SelectedNodes.First());
        var minX = set.Min(n => n.X);
        foreach (var n in set)
            n.X = minX;
        LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    [RelayCommand]
    private void AlignTop()
    {
        if (!CanAlignSelection)
            return;
        PushUndo();
        var set = GetMoveSet(SelectedNodes.First());
        var minY = set.Min(n => n.Y);
        foreach (var n in set)
            n.Y = minY;
        LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    [RelayCommand]
    private void DistributeHorizontal()
    {
        if (!CanDistributeSelection)
            return;
        PushUndo();
        var set = GetMoveSet(SelectedNodes.First()).OrderBy(n => n.X).ToList();
        var minLeft = set.First().X;
        var maxRight = set.Max(n => n.X + n.Width);
        var gap = (maxRight - minLeft - set.Sum(n => n.Width)) / (set.Count - 1);
        var x = minLeft;
        foreach (var n in set)
        {
            n.X = Snap(x);
            x += n.Width + gap;
        }
        LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    [RelayCommand]
    private void DistributeVertical()
    {
        if (!CanDistributeSelection)
            return;
        PushUndo();
        var set = GetMoveSet(SelectedNodes.First()).OrderBy(n => n.Y).ToList();
        var minTop = set.First().Y;
        var maxBottom = set.Max(n => n.Y + n.Height);
        var gap = (maxBottom - minTop - set.Sum(n => n.Height)) / (set.Count - 1);
        var y = minTop;
        foreach (var n in set)
        {
            n.Y = Snap(y);
            y += n.Height + gap;
        }
        LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    // ── 待摆放设备（采集域 − 已摆放 SN；拖出即摆）────────────────────

    private void RefreshUnplacedDevices()
    {
        var occupied = Nodes
            .Where(n => n.Kind == TopologyNodeKind.Device)
            .Select(n => (n.DeviceSn ?? "").Trim())
            .Where(sn => sn.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        UnplacedDevices.Clear();
        foreach (var sn in CurrentDirectory.PdSns.Where(sn => !occupied.Contains(sn)))
            UnplacedDevices.Add(new UnplacedDeviceEntry { Sn = sn, DeviceType = "Pd" });
        foreach (var sn in CurrentDirectory.WbaSns.Where(sn => !occupied.Contains(sn)))
            UnplacedDevices.Add(new UnplacedDeviceEntry { Sn = sn, DeviceType = "Wba" });
        OnPropertyChanged(nameof(UnplacedSummary));
    }

    /// <summary>自动落点摆放（双击待摆放条目）：空闲位置扫描。</summary>
    public void PlaceUnplaced(string sn, string deviceType)
    {
        var (x, y) = FindSpawnPosition(300, 74);
        PlaceUnplaced(sn, deviceType, x, y);
    }

    /// <summary>摆放设备到指定画布位置：网格吸附；落在机柜框上则归属并落座。重复 SN 拒绝（与校验一致）。</summary>
    public void PlaceUnplaced(string sn, string deviceType, double x, double y)
    {
        sn = (sn ?? "").Trim();
        if (sn.Length == 0)
            return;
        if (Nodes.Any(n => n.Kind == TopologyNodeKind.Device
            && string.Equals((n.DeviceSn ?? "").Trim(), sn, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = $"设备 {sn} 已在拓扑中";
            return;
        }

        PushUndo();
        _captureSuppressed = true;
        try
        {
            var node = new DesignerNodeViewModel(_channelCountBySn)
            {
                Id = NextNodeId(TopologyNodeKind.Device),
                Kind = TopologyNodeKind.Device,
                DeviceType = deviceType,
                DeviceSn = sn,
                X = Math.Max(0, Snap(x)),
                Y = Math.Max(0, Snap(y))
            };
            node.PropertyChanged += OnNodePropertyChanged;
            Nodes.Add(node);
            UpdateSnCandidates(node);
            SelectSingle(node);
            SelectedLink = null;
            UpdateMembershipByPosition(node); // 落在机柜框上 → 归属（随后落座）
            ClearDropTargets();
            LayoutAllRacks();
            RefreshRackCandidates();
            RefreshValidation();
            StatusText = $"已摆放 {sn}" + (node.ContainerId.Length > 0 ? $" → {node.ContainerId}" : "");
        }
        finally { _captureSuppressed = false; }
    }

    public int BatchPlaceUnplaced(IEnumerable<UnplacedDeviceEntry> entries, string rackId, bool recordUndo = true)
    {
        var rack = Nodes.FirstOrDefault(n => n.Kind == TopologyNodeKind.Rack
            && string.Equals(n.Id, (rackId ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (rack is null)
        {
            StatusText = "批量入柜失败：请选择有效机柜";
            return 0;
        }

        var candidates = (entries ?? Enumerable.Empty<UnplacedDeviceEntry>())
            .GroupBy(e => (e.Sn ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Where(e => e.Sn?.Trim().Length > 0
                && !Nodes.Any(n => n.Kind == TopologyNodeKind.Device
                    && string.Equals((n.DeviceSn ?? "").Trim(), e.Sn.Trim(), StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (candidates.Count == 0)
        {
            StatusText = "没有可入柜的设备";
            return 0;
        }

        if (recordUndo)
            PushUndo();
        var placed = 0;
        DesignerNodeViewModel? last = null;
        var nextY = Nodes.Where(n => n.Kind == TopologyNodeKind.Device
                && string.Equals(n.ContainerId, rack.Id, StringComparison.OrdinalIgnoreCase))
            .Select(n => (double?)n.Y + n.Height + GridSnap)
            .Max() ?? rack.Y;
        _captureSuppressed = true;
        _suspendLayout = true;
        try
        {
            foreach (var entry in candidates)
            {
                var node = new DesignerNodeViewModel(_channelCountBySn)
                {
                    Id = NextNodeId(TopologyNodeKind.Device),
                    Kind = TopologyNodeKind.Device,
                    DeviceType = entry.DeviceType,
                    DeviceSn = entry.Sn.Trim(),
                    ContainerId = rack.Id,
                    X = rack.X,
                    Y = nextY + placed * GridSnap
                };
                node.PropertyChanged += OnNodePropertyChanged;
                Nodes.Add(node);
                UpdateSnCandidates(node);
                last = node;
                placed++;
            }
        }
        finally
        {
            _suspendLayout = false;
            _captureSuppressed = false;
        }

        LayoutAllRacks();
        RefreshRackCandidates();
        RefreshValidation();
        if (last is not null)
            SelectSingle(last);
        StatusText = $"批量入柜完成：{placed} 台 → {rack.Id}";
        return placed;
    }

    /// <summary>从待摆放面板拖出时：悬停机柜框高亮预览（不改归属）。</summary>
    public void PreviewDropTarget(double x, double y)
    {
        var hit = Nodes.FirstOrDefault(r => r.Kind == TopologyNodeKind.Rack && r.ContainsPoint(x, y));
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            rack.IsDropTarget = ReferenceEquals(rack, hit);
    }

    public void ClearDropTargets()
    {
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            rack.IsDropTarget = false;
    }

    private void RefreshRackCandidates()
    {
        RackCandidates.Clear();
        RackCandidates.Add("");
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            RackCandidates.Add(rack.Id);
    }

    // ── 元件添加 / 删除 ────────────────────────────────────────

    private string NextNodeId(TopologyNodeKind kind)
    {
        // 重开文件/撤销重放后 _nodeSeq 复位，必须跳过已存在的 Id（否则新加节点撞 ID 校验错误）
        string id;
        do { id = $"{kind.ToString().ToLowerInvariant()}-{_nodeSeq++}"; }
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)));
        return id;
    }

    [RelayCommand]
    private void AddNode(string kindName)
    {
        var kind = Enum.TryParse<TopologyNodeKind>(kindName, true, out var parsed) ? parsed : TopologyNodeKind.Station;
        PushUndo();
        _captureSuppressed = true;
        try { AddNodeCore(kind); }
        finally { _captureSuppressed = false; }
    }

    /// <summary>按设备类型添加（元件面板类型按钮）：预填该类型首个未占用的 SN。</summary>
    [RelayCommand]
    private void AddDevice(string typeKey)
    {
        PushUndo();
        _captureSuppressed = true;
        try
        {
            var node = AddNodeCore(TopologyNodeKind.Device);
            node.DeviceType = (typeKey ?? "").Trim();
            node.DeviceSn = DefaultSnForType(node.DeviceType);
            UpdateSnCandidates(node);
        }
        finally { _captureSuppressed = false; }
    }

    /// <summary>自定义设备类型：输入 Key → 添加该类型设备（Key 持久化于节点 deviceType 字段）。</summary>
    [RelayCommand]
    private void AddCustomDevice()
    {
        var key = InputDialog.Prompt("自定义设备类型", "设备类型 Key（写入节点 deviceType 字段，如 Otdr、Sensor）：");
        if (string.IsNullOrWhiteSpace(key))
            return;

        key = key.Trim();
        AddDevice(key);
        StatusText = DeviceTypeCatalog.IsBuiltIn(key)
            ? $"已添加 {DeviceTypeCatalog.ForKey(key).DisplayName}"
            : $"已添加自定义设备类型「{key}」";
    }

    private DesignerNodeViewModel AddNodeCore(TopologyNodeKind kind)
    {
        var node = new DesignerNodeViewModel(_channelCountBySn)
        {
            Id = NextNodeId(kind),
            Kind = kind
        };

        if (kind == TopologyNodeKind.Splitter)
            node.PortCount = 8;

        // 落点避开机柜框与现有图元：新增即落入机柜框 → 随手一拖就被吸入且（修复前）出不来
        (node.X, node.Y) = FindSpawnPosition(node.Width, node.Height);

        node.PropertyChanged += OnNodePropertyChanged;
        Nodes.Add(node);
        SelectSingle(node);
        SelectedLink = null;
        RefreshRackCandidates();
        RefreshValidation();
        return node;
    }

    public static string BatchCreateLabel(TopologyNodeKind kind, string? namePrefix, int number)
    {
        var prefix = string.IsNullOrWhiteSpace(namePrefix)
            ? kind switch
            {
                TopologyNodeKind.Rack => "机柜 ",
                TopologyNodeKind.Splitter => "分光器 ",
                _ => "工位 "
            }
            : namePrefix;
        return $"{prefix}{Math.Max(1, number):00}";
    }

    public int BatchCreateNodes(
        TopologyNodeKind kind,
        string? namePrefix,
        int startNumber,
        int count,
        int portCount,
        BatchCreateLayout layout,
        bool recordUndo = true)
    {
        if (kind is not (TopologyNodeKind.Rack or TopologyNodeKind.Splitter or TopologyNodeKind.Station))
        {
            StatusText = "批量创建仅支持机柜、分光器和工位";
            return 0;
        }
        if (startNumber < 1 || count is < 1 or > 200 || kind == TopologyNodeKind.Splitter && portCount < 1)
        {
            StatusText = "批量创建参数无效：起始编号 ≥ 1，数量 1～200，分光器端口数 ≥ 1";
            return 0;
        }

        var size = BatchNodeSize(kind);
        var columns = layout switch
        {
            BatchCreateLayout.Horizontal => count,
            BatchCreateLayout.Vertical => 1,
            _ => (int)Math.Ceiling(Math.Sqrt(count))
        };
        var rows = (int)Math.Ceiling(count / (double)columns);
        var stepX = Snap(size.Width + 40);
        var stepY = Snap(size.Height + 30);
        var blockWidth = (columns - 1) * stepX + size.Width;
        var blockHeight = (rows - 1) * stepY + size.Height;
        var origin = FindBatchSpawnArea(blockWidth, blockHeight);

        if (recordUndo)
            PushUndo();
        DesignerNodeViewModel? last = null;
        _captureSuppressed = true;
        _suspendLayout = true;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var column = i % columns;
                var row = i / columns;
                var node = new DesignerNodeViewModel(_channelCountBySn)
                {
                    Id = NextNodeId(kind),
                    Kind = kind,
                    Label = BatchCreateLabel(kind, namePrefix, startNumber + i),
                    PortCount = kind == TopologyNodeKind.Splitter ? portCount : 0,
                    X = Snap(origin.X + column * stepX),
                    Y = Snap(origin.Y + row * stepY)
                };
                node.PropertyChanged += OnNodePropertyChanged;
                Nodes.Add(node);
                last = node;
            }
        }
        finally
        {
            _suspendLayout = false;
            _captureSuppressed = false;
        }

        LayoutAllRacks();
        RefreshRackCandidates();
        RefreshValidation();
        RecomputeCanvasExtent();
        if (last is not null)
            SelectSingle(last);
        SelectedLink = null;
        StatusText = $"批量创建完成：{BatchCreateLabel(kind, namePrefix, startNumber)} 起，共 {count} 个";
        return count;
    }

    private static (double Width, double Height) BatchNodeSize(TopologyNodeKind kind)
    {
        if (kind == TopologyNodeKind.Rack)
        {
            var empty = TopologyLayoutEngine.LayoutRack("", 0, 0, Array.Empty<TopologyLayoutNode>());
            return (Math.Max(empty.FrameW, TopologyLayoutEngine.NodeWidth(TopologyLayoutNodeKind.Rack)),
                Math.Max(empty.FrameH, TopologyLayoutEngine.NodeHeight(TopologyLayoutNodeKind.Rack)));
        }
        return (TopologyLayoutEngine.NodeWidth((TopologyLayoutNodeKind)(int)kind),
            TopologyLayoutEngine.NodeHeight((TopologyLayoutNodeKind)(int)kind));
    }

    private (double X, double Y) FindBatchSpawnArea(double width, double height)
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var x = Snap(80 + attempt % 8 * 80);
            var y = Snap(80 + attempt / 8 * 80);
            if (IsFreeArea(x, y, width, height))
                return (x, y);
        }

        var fallbackRight = Nodes.Count == 0
            ? 80
            : Nodes.Max(n => n.Kind == TopologyNodeKind.Rack ? n.FrameX + n.FrameW : n.X + n.Width);
        return (Snap(fallbackRight + 60), 80);
    }

    public BusinessTemplatePreview PreviewBusinessTemplate(BusinessTemplateRequest request)
    {
        var preview = new BusinessTemplatePreview { Request = request };
        if (request.Kind == BusinessTemplateKind.StandardRack)
        {
            if (request.RackNumber < 1)
                preview.Errors.Add("机柜编号必须 ≥ 1");
            foreach (var device in request.SelectedDevices)
            {
                if (!UnplacedDevices.Any(u => string.Equals(u.Sn, device.Sn, StringComparison.OrdinalIgnoreCase)))
                    preview.Errors.Add($"设备 {device.Sn} 已在拓扑中或不在待摆放清单");
            }
            preview.NewNodeCount = 1 + request.SelectedDevices.Count;
            preview.Summary = request.SelectedDevices.Count == 0
                ? $"{BatchCreateLabel(TopologyNodeKind.Rack, request.RackPrefix, request.RackNumber)}（空机柜）"
                : $"{BatchCreateLabel(TopologyNodeKind.Rack, request.RackPrefix, request.RackNumber)} + {request.SelectedDevices.Count} 台设备自动入柜";
            return preview;
        }

        if (request.StationStart < 1 || request.StationCount is < 1 or > 200)
            preview.Errors.Add("工位起始编号必须 ≥ 1，数量 1～200");
        if (request.Kind == BusinessTemplateKind.StationGroup)
        {
            preview.NewNodeCount = request.StationCount;
            preview.Summary = $"工位组 {BatchCreateLabel(TopologyNodeKind.Station, request.StationPrefix, request.StationStart)} 起，共 {request.StationCount} 个";
            return preview;
        }

        if (request.SourceDevice is not { Kind: TopologyNodeKind.Device, ChannelCount: > 0 } source)
        {
            preview.Errors.Add("请选择具有通道清单的来源 PD");
            return preview;
        }
        var parsed = ChannelRangeParser.Parse(request.ChannelExpression, source.ChannelCount);
        if (!parsed.IsValid)
            preview.Errors.Add(parsed.Error ?? "通道表达式无效");
        if (parsed.Channels.Count == 0)
            preview.Errors.Add("至少选择一个来源通道");
        foreach (var channel in parsed.Channels)
        {
            if (Links.Any(l => l.FromNode == source && l.FromChannelIndex == channel - 1))
                preview.Errors.Add($"{source.DeviceSn} CH{channel} 已有连接，模板不会覆盖或改接");
        }
        if (request.Kind == BusinessTemplateKind.SplitChain
            && request.ExistingSplitter?.Kind != TopologyNodeKind.Splitter)
        {
            preview.Errors.Add("分光链路模板需要选择现有分光器");
        }
        if (request.Kind == BusinessTemplateKind.PdOpticalPath)
        {
            if (request.SplitterStart < 1)
                preview.Errors.Add("新建分光器编号必须 ≥ 1");
            if (request.SplitterPortCount < 1)
                preview.Errors.Add("新建分光器端口数必须 ≥ 1");
        }

        preview.NewNodeCount = request.StationCount + (request.Kind == BusinessTemplateKind.PdOpticalPath ? 1 : 0);
        preview.NewLinkCount = parsed.Channels.Count + request.StationCount;
        var splitterText = request.Kind == BusinessTemplateKind.SplitChain
            ? request.ExistingSplitter is null ? "（未选择分光器）" : DisplayNode(request.ExistingSplitter)
            : BatchCreateLabel(TopologyNodeKind.Splitter, request.SplitterPrefix, request.SplitterStart);
        preview.Summary = $"{source.DeviceSn} {ChannelRangeParser.Format(parsed.Channels)} → {splitterText} → {request.StationCount} 个工位";
        return preview;
    }

    public int ApplyBusinessTemplate(BusinessTemplatePreview preview)
    {
        if (!preview.CanApply)
        {
            StatusText = $"模板未应用：{preview.DisplayText}";
            return 0;
        }

        var request = preview.Request;
        PushUndo();
        if (request.Kind == BusinessTemplateKind.StandardRack)
        {
            BatchCreateNodes(TopologyNodeKind.Rack, request.RackPrefix, request.RackNumber, 1, 0,
                BatchCreateLayout.Horizontal, recordUndo: false);
            var rack = Nodes.Last();
            if (request.SelectedDevices.Count > 0)
                BatchPlaceUnplaced(request.SelectedDevices, rack.Id, recordUndo: false);
        }
        else if (request.Kind == BusinessTemplateKind.StationGroup)
        {
            BatchCreateNodes(TopologyNodeKind.Station, request.StationPrefix, request.StationStart,
                request.StationCount, 0, request.StationLayout, recordUndo: false);
        }
        else
        {
            var splitter = request.ExistingSplitter;
            if (request.Kind == BusinessTemplateKind.PdOpticalPath)
            {
                BatchCreateNodes(TopologyNodeKind.Splitter, request.SplitterPrefix, request.SplitterStart,
                    1, request.SplitterPortCount, BatchCreateLayout.Horizontal, recordUndo: false);
                splitter = Nodes.Last();
            }

            var firstStationIndex = Nodes.Count;
            BatchCreateNodes(TopologyNodeKind.Station, request.StationPrefix, request.StationStart,
                request.StationCount, 0, request.StationLayout, recordUndo: false);
            var stations = Nodes.Skip(firstStationIndex).ToList();
            var channels = ChannelRangeParser.Parse(request.ChannelExpression, request.SourceDevice!.ChannelCount).Channels;
            foreach (var channel in channels)
                AddLinkCore(request.SourceDevice!, channel - 1, splitter!);
            foreach (var station in stations)
                AddLinkCore(splitter!, -1, station);
        }

        RefreshValidation();
        StatusText = $"模板已应用：{preview.Summary}";
        return preview.NewNodeCount;
    }

    /// <summary>找空闲落点：级联候选位逐个试探（不压任何机柜框/图元），密集画布兜底到最右内容之外。</summary>
    private (double X, double Y) FindSpawnPosition(double width, double height)
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var x = Snap(160 + attempt * GridSnap * 3);
            var y = Snap(80 + (attempt % 3) * GridSnap * 4);
            if (IsFreeArea(x, y, width, height))
                return (x, y);
        }

        var fallbackRight = Nodes.Count == 0
            ? 160
            : Nodes.Max(n => n.Kind == TopologyNodeKind.Rack ? n.FrameX + n.FrameW : n.X + n.Width);
        return (Snap(fallbackRight + 60), 80);
    }

    /// <summary>矩形区域（含边距）是否不与任何节点/机柜框相交。</summary>
    private bool IsFreeArea(double x, double y, double width, double height)
    {
        const double margin = 20;
        foreach (var n in Nodes)
        {
            var nx = n.Kind == TopologyNodeKind.Rack ? n.FrameX : n.X;
            var ny = n.Kind == TopologyNodeKind.Rack ? n.FrameY : n.Y;
            var nw = n.Kind == TopologyNodeKind.Rack ? n.FrameW : n.Width;
            var nh = n.Kind == TopologyNodeKind.Rack ? n.FrameH : n.Height;
            if (x < nx + nw + margin && x + width + margin > nx
                && y < ny + nh + margin && y + height + margin > ny)
                return false;
        }
        return true;
    }

    /// <summary>该类型的默认 SN：内置类型取清单中首个未被占用的 SN；WM 取系统级单台身份（AlarmService 侧缺省 "WM"）。</summary>
    private string DefaultSnForType(string typeKey)
    {
        var directory = CurrentDirectory;
        IEnumerable<string> candidates = typeKey.Equals("Pd", StringComparison.OrdinalIgnoreCase) ? directory.PdSns
            : typeKey.Equals("Wba", StringComparison.OrdinalIgnoreCase) ? directory.WbaSns
            : typeKey.Equals("Wm", StringComparison.OrdinalIgnoreCase) ? new[] { "WM" }
            : Array.Empty<string>();

        var occupied = Nodes
            .Where(n => n.Kind == TopologyNodeKind.Device)
            .Select(n => (n.DeviceSn ?? "").Trim())
            .Where(sn => sn.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return candidates.FirstOrDefault(sn => !occupied.Contains(sn)) ?? "";
    }

    /// <summary>按设备类型刷新节点属性面板的 SN 候选（未定/自定义类型 = 全部候选，可自由输入）。</summary>
    private void UpdateSnCandidates(DesignerNodeViewModel node)
    {
        if (node.Kind != TopologyNodeKind.Device)
        {
            node.SnCandidates = new List<string>();
            return;
        }

        var type = (node.DeviceType ?? "").Trim();
        node.SnCandidates = type.Equals("Pd", StringComparison.OrdinalIgnoreCase) ? CurrentDirectory.PdSns.ToList()
            : type.Equals("Wba", StringComparison.OrdinalIgnoreCase) ? CurrentDirectory.WbaSns.ToList()
            : type.Equals("Wm", StringComparison.OrdinalIgnoreCase) ? new List<string> { "WM" }
            : DeviceSnCandidates.ToList();
    }

    /// <summary>元件面板类型条目 = 内置类型 + 文档中出现的自定义类型（重开文档自动恢复）。</summary>
    private void RefreshDeviceTypePalette()
    {
        DeviceTypeEntries.Clear();
        foreach (var descriptor in DeviceTypeCatalog.BuiltIns)
            DeviceTypeEntries.Add(descriptor);

        var customs = Nodes
            .Select(n => (n.DeviceType ?? "").Trim())
            .Where(t => t.Length > 0 && !DeviceTypeCatalog.IsBuiltIn(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase);
        foreach (var custom in customs)
            DeviceTypeEntries.Add(DeviceTypeCatalog.ForKey(custom));

        DeviceTypeKeys.Clear();
        DeviceTypeKeys.Add("");
        foreach (var descriptor in DeviceTypeEntries)
            DeviceTypeKeys.Add(descriptor.Key);
    }

    [RelayCommand]
    private void DeleteSelection()
    {
        if (SelectedNode is null && SelectedLink is null)
            return;

        PushUndo();
        _captureSuppressed = true;
        try
        {
            if (SelectedLink is { } link)
            {
                Links.Remove(link);
                SelectedLink = null;
            }
            else
            {
                var toDelete = SelectedNodes.Count > 0 ? SelectedNodes.ToList()
                    : SelectedNode is { } single ? new List<DesignerNodeViewModel> { single }
                    : new List<DesignerNodeViewModel>();
                foreach (var node in toDelete)
                {
                    // 删除节点同时删除端点引用它的所有连线
                    foreach (var attached in Links.Where(l => l.FromNode == node || l.ToNode == node).ToList())
                        Links.Remove(attached);
                    if (node.Kind == TopologyNodeKind.Rack)
                    {
                        // 删除机柜：成员解除归属（避免悬空容器引用）
                        foreach (var member in Nodes.Where(n => string.Equals(n.ContainerId, node.Id, StringComparison.OrdinalIgnoreCase)))
                            member.ContainerId = "";
                    }
                    Nodes.Remove(node);
                }
                SetSelection(Array.Empty<DesignerNodeViewModel>());
            }
        }
        finally { _captureSuppressed = false; }

        RefreshRackCandidates();
        RefreshValidation();
    }

    // ── 拖动（Thumb 事件由窗口 code-behind 转发，网格吸附）──────

    public void BeginDrag(DesignerNodeViewModel node)
    {
        if (!SelectedNodes.Contains(node))
            SelectSingle(node); // 点选未选中节点 = 单选；已选节点保留多选（组移动）
        SelectedLink = null;
        CloseEditTransaction();
        GuideX = null;
        GuideY = null;
        _dragStartSnapshot = ExportSettings(); // 延迟快照：仅在真的位移过才入栈（点击不产生空撤销步）
        _dragMoved = false;
        _captureSuppressed = true;
        _draggedNode = node; // 拖拽期间机柜框排除它（见 LayoutAllRacks 注释）
    }

    /// <summary>拖拽结束：清排除标记 + 全量重算框（把设备包进最终归属的机柜）；位移过才把前态入撤销栈。</summary>
    public void EndDrag()
    {
        _captureSuppressed = false;
        GuideX = null;
        GuideY = null;
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            rack.IsDropTarget = false;
        if (_draggedNode is null)
        {
            _dragStartSnapshot = null;
            return;
        }
        var leader = _draggedNode;
        _draggedNode = null;
        // 组内其余设备也按各自中心判归属（leader 已逐 delta 评估）
        foreach (var device in GetMoveSet(leader).Where(n => n.Kind == TopologyNodeKind.Device && !ReferenceEquals(n, leader)))
            UpdateMembershipByPosition(device);
        LayoutAllRacks();
        RecomputeCanvasExtent();

        if (_dragMoved && _dragStartSnapshot is not null)
        {
            _undoStack.Push(_dragStartSnapshot);
            _redoStack.Clear();
            CapUndoStack();
            CanUndo = true;
            CanRedo = false;
        }
        _dragStartSnapshot = null;
    }

    public void Drag(DesignerNodeViewModel node, double deltaX, double deltaY)
    {
        var (newX, newY) = SnapWithGuides(node,
            Math.Max(0, node.X + deltaX), Math.Max(0, node.Y + deltaY));
        var dx = newX - node.X;
        var dy = newY - node.Y;
        if (dx != 0 || dy != 0)
            _dragMoved = true;

        node.X = newX;
        node.Y = newY;
        // 组移动：多选时其余节点按相同增量（已选机柜的成员由落座跟随，不重复位移）
        foreach (var other in GetMoveSet(node).Where(n => !ReferenceEquals(n, node)))
        {
            other.X = Math.Max(0, other.X + dx);
            other.Y = Math.Max(0, other.Y + dy);
        }

        if (node.Kind == TopologyNodeKind.Device)
            UpdateMembershipByPosition(node);
        else
            LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    /// <summary>组移动/对齐的作用集：多选时排除已选机柜的成员（它们随机柜落座跟随，避免双份位移）。</summary>
    private List<DesignerNodeViewModel> GetMoveSet(DesignerNodeViewModel leader)
    {
        if (!SelectedNodes.Contains(leader) || SelectedNodes.Count <= 1)
            return new List<DesignerNodeViewModel> { leader };
        var selectedRacks = SelectedNodes
            .Where(n => n.Kind == TopologyNodeKind.Rack)
            .Select(n => n.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SelectedNodes
            .Where(n => !selectedRacks.Contains(n.ContainerId))
            .ToList();
    }

    /// <summary>拖动机柜 = 组移动：父容器模型下移动坐标源 rack.X/Y，子项槽位由落座自动跟随。</summary>
    public void DragRack(DesignerNodeViewModel rack, double deltaX, double deltaY)
    {
        var (newX, newY) = SnapWithGuides(rack,
            Math.Max(0, rack.X + deltaX), Math.Max(0, rack.Y + deltaY));
        if (newX != rack.X || newY != rack.Y)
            _dragMoved = true;
        rack.X = newX;
        rack.Y = newY;
        LayoutAllRacks();
        RecomputeCanvasExtent();
    }

    // ── 智能参考线（Draw.io 式 smart guides）────────────────────
    // 对【原始拖拽位置】评估与其他图元的边线/中线（左中右 / 上中下）对齐：
    // 阈值内 → 吸附到参考线并显示参考线（GuideX/GuideY）；否则退回 10px 网格吸附。
    // 参考线吸附 > 网格吸附——意义恰在非网格参考线（机柜框右缘等由内容派生的几何）。
    // 机柜框用 Frame 几何、其余节点用 X/Y/宽高；拖拽结束清空参考线。

    private const double GuideThreshold = 5;

    private (double X, double Y) SnapWithGuides(DesignerNodeViewModel node, double rawX, double rawY)
    {
        var w = node.Kind == TopologyNodeKind.Rack ? node.FrameW : node.Width;
        var h = node.Kind == TopologyNodeKind.Rack ? node.FrameH : node.Height;
        var candidatesX = new[] { rawX, rawX + w / 2, rawX + w };
        var candidatesY = new[] { rawY, rawY + h / 2, rawY + h };

        var bestX = GuideThreshold + 0.001;
        var bestY = GuideThreshold + 0.001;
        var adjustX = 0.0;
        var adjustY = 0.0;
        double? lineX = null;
        double? lineY = null;

        foreach (var other in Nodes)
        {
            if (ReferenceEquals(other, node))
                continue;
            var ox = other.Kind == TopologyNodeKind.Rack ? other.FrameX : other.X;
            var oy = other.Kind == TopologyNodeKind.Rack ? other.FrameY : other.Y;
            var ow = other.Kind == TopologyNodeKind.Rack ? other.FrameW : other.Width;
            var oh = other.Kind == TopologyNodeKind.Rack ? other.FrameH : other.Height;

            foreach (var refX in new[] { ox, ox + ow / 2, ox + ow })
            {
                foreach (var candidate in candidatesX)
                {
                    var delta = refX - candidate;
                    if (Math.Abs(delta) < bestX)
                    {
                        bestX = Math.Abs(delta);
                        adjustX = delta;
                        lineX = refX;
                    }
                }
            }
            foreach (var refY in new[] { oy, oy + oh / 2, oy + oh })
            {
                foreach (var candidate in candidatesY)
                {
                    var delta = refY - candidate;
                    if (Math.Abs(delta) < bestY)
                    {
                        bestY = Math.Abs(delta);
                        adjustY = delta;
                        lineY = refY;
                    }
                }
            }
        }

        GuideX = lineX;
        GuideY = lineY;
        return (
            Math.Max(0, lineX.HasValue ? rawX + adjustX : Snap(rawX)),
            Math.Max(0, lineY.HasValue ? rawY + adjustY : Snap(rawY)));
    }

    private static double Snap(double value) => Math.Round(value / GridSnap) * GridSnap;

    // ── 连线状态机 ─────────────────────────────────────────────

    [RelayCommand]
    private void ToggleLinkMode()
    {
        IsLinkMode = !IsLinkMode;
        ClearLinkState();
        if (IsLinkMode)
            LinkHint = "连线模式：点源/目标，或按住锚点拖出连线";
    }

    /// <summary>连线模式外：普通点击 = 选中（属性面板）；连线模式内：驱动状态机。</summary>
    [RelayCommand]
    private void NodeClick(DesignerNodeViewModel node)
    {
        if (!IsLinkMode)
        {
            SelectSingle(node);
            SelectedLink = null;
            return;
        }

        if (_linkSourceNode is null)
        {
            if (node.Kind == TopologyNodeKind.Device)
            {
                // 通道源：先选通道
                _linkSourceNode = node;
                LinkCandidateChannels.Clear();
                var sn = (node.DeviceSn ?? "").Trim();
                if (_channelCountBySn.TryGetValue(sn, out var count) && count > 0)
                {
                    for (var i = 0; i < count; i++)
                        LinkCandidateChannels.Add($"CH{i + 1}");
                    IsChooseChannelVisible = true;
                    LinkHint = "选择作为源的通道";
                }
                else
                {
                    // 设备无通道（WBA/WM/自定义/未加载清单）——不允许作为通道源
                    _linkSourceNode = null;
                    LinkHint = "该设备没有通道（WBA/WM/自定义或未加载设备清单），不能作为通道源";
                }
            }
            else
            {
                _linkSourceNode = node;
                node.IsLinkSource = true;
                LinkHint = $"已选源「{node.Label}」，点击目标节点完成连线";
            }
        }
        else
        {
            CompleteLinkTo(node);
        }
    }

    /// <summary>通道源选择面板：选定通道后进入"选目标"阶段。</summary>
    [RelayCommand]
    private void ChooseLinkChannel(string channelText)
    {
        if (_linkSourceNode is null || !channelText.StartsWith("CH", StringComparison.OrdinalIgnoreCase))
            return;

        if (!int.TryParse(channelText[2..], out var channelNumber) || channelNumber < 1)
            return;

        _linkSourceChannelIndex = channelNumber - 1;
        _linkSourceNode.IsLinkSource = true;
        IsChooseChannelVisible = false;

        // 橡皮筋路径：落点目标已确定，选通道即成线；点选路径：回到"点目标"阶段
        if (_pendingWireTarget is not null)
        {
            var target = _pendingWireTarget;
            _pendingWireTarget = null;
            CompleteLinkTo(target);
            return;
        }
        LinkHint = $"已选源 {_linkSourceNode.DeviceSn} CH{channelNumber}，点击目标节点完成连线";
    }

    private void CompleteLinkTo(DesignerNodeViewModel target)
    {
        var source = _linkSourceNode!;
        if (source == target)
        {
            LinkHint = "不能连接到自身";
            return;
        }

        var exists = Links.Any(l => l.FromNode == source && l.ToNode == target
            && l.FromChannelIndex == _linkSourceChannelIndex);
        if (!exists)
        {
            PushUndo();
            AddLinkCore(source, _linkSourceChannelIndex, target);
        }

        ClearLinkState();
        RefreshValidation();
    }

    private void AddLinkCore(DesignerNodeViewModel source, int channelIndex, DesignerNodeViewModel target)
    {
        var link = new DesignerLinkViewModel
        {
            FromNode = source,
            FromChannelIndex = channelIndex,
            ToNode = target
        };
        link.Attach();
        Links.Add(link);
    }

    public IReadOnlyList<DesignerNodeViewModel> GetBatchSourceDevices() => Nodes
        .Where(n => n.Kind == TopologyNodeKind.Device && n.ChannelCount > 0)
        .OrderBy(n => n.DeviceSn, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public IReadOnlyList<DesignerNodeViewModel> GetBatchSourceNodes() => Nodes
        .Where(n => n.Kind is TopologyNodeKind.Splitter or TopologyNodeKind.Station)
        .OrderBy(n => n.Label, StringComparer.OrdinalIgnoreCase)
        .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public IReadOnlyList<DesignerNodeViewModel> GetBatchTargetNodes() => Nodes
        .Where(n => n.Kind != TopologyNodeKind.Rack)
        .OrderBy(n => n.Label, StringComparer.OrdinalIgnoreCase)
        .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public BatchLinkPlan PreviewBatchLinks(
        BatchLinkMode mode,
        DesignerNodeViewModel? source,
        IEnumerable<int>? channels,
        IEnumerable<DesignerNodeViewModel>? targets)
    {
        var plan = new BatchLinkPlan();
        if (source is null)
        {
            plan.Errors.Add("请选择来源节点");
            return plan;
        }

        var targetList = (targets ?? Enumerable.Empty<DesignerNodeViewModel>())
            .Where(t => t is not null)
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        if (targetList.Count == 0)
            plan.Errors.Add("请选择目标节点");

        if (mode == BatchLinkMode.NodeToMultipleTargets)
        {
            if (source.Kind is TopologyNodeKind.Device or TopologyNodeKind.Rack)
                plan.Errors.Add("节点扇出模式的来源必须是分光器或工位");
            foreach (var target in targetList)
                AddBatchLinkItem(plan, source, -1, target);
            return plan;
        }

        if (source.Kind != TopologyNodeKind.Device || source.ChannelCount <= 0)
        {
            plan.Errors.Add("通道来源必须是具有通道清单的设备");
            return plan;
        }

        var channelList = (channels ?? Enumerable.Empty<int>()).Distinct().OrderBy(i => i).ToList();
        if (channelList.Count == 0)
            plan.Errors.Add("请选择至少一个通道");
        foreach (var invalid in channelList.Where(i => i < 0 || i >= source.ChannelCount))
            plan.Errors.Add($"CH{invalid + 1} 超出设备通道范围");
        channelList = channelList.Where(i => i >= 0 && i < source.ChannelCount).ToList();

        if (mode == BatchLinkMode.ChannelsToOrderedTargets && channelList.Count != targetList.Count)
            plan.Errors.Add($"一对一模式要求通道数与目标数一致（当前 {channelList.Count} : {targetList.Count}）");

        if (mode == BatchLinkMode.ChannelsToOrderedTargets)
        {
            foreach (var pair in channelList.Zip(targetList))
                AddBatchLinkItem(plan, source, pair.First, pair.Second);
        }
        else
        {
            foreach (var channel in channelList)
            foreach (var target in targetList)
                AddBatchLinkItem(plan, source, channel, target);
        }
        return plan;
    }

    private void AddBatchLinkItem(
        BatchLinkPlan plan,
        DesignerNodeViewModel source,
        int channelIndex,
        DesignerNodeViewModel target)
    {
        var status = BatchLinkItemStatus.Create;
        if (ReferenceEquals(source, target))
        {
            status = BatchLinkItemStatus.Invalid;
        }
        else
        {
            var duplicate = Links.Any(l => l.FromNode == source && l.ToNode == target
                    && l.FromChannelIndex == channelIndex)
                || plan.Items.Any(l => l.FromNode == source && l.ToNode == target
                    && l.FromChannelIndex == channelIndex);
            if (duplicate)
            {
                status = BatchLinkItemStatus.Duplicate;
            }
            else if (channelIndex >= 0 && (Links.Any(l => l.FromNode == source
                         && l.FromChannelIndex == channelIndex && l.ToNode != target)
                     || plan.Items.Any(l => l.FromNode == source
                         && l.FromChannelIndex == channelIndex && l.ToNode != target)))
            {
                status = BatchLinkItemStatus.Conflict;
            }
        }

        plan.Items.Add(new BatchLinkItem
        {
            FromNode = source,
            FromChannelIndex = channelIndex,
            ToNode = target,
            Status = status
        });
    }

    public BatchLinkResult ApplyBatchLinks(BatchLinkPlan plan)
    {
        if (!plan.CanApply)
        {
            StatusText = $"批量连线未应用：{plan.Summary}";
            return new BatchLinkResult(0, plan.DuplicateCount);
        }

        PushUndo();
        var created = 0;
        _captureSuppressed = true;
        try
        {
            foreach (var item in plan.Items.Where(i => i.Status == BatchLinkItemStatus.Create))
            {
                AddLinkCore(item.FromNode, item.FromChannelIndex, item.ToNode);
                created++;
            }
        }
        finally { _captureSuppressed = false; }

        RefreshValidation();
        StatusText = $"批量连线完成：新增 {created}，重复跳过 {plan.DuplicateCount}";
        return new BatchLinkResult(created, plan.DuplicateCount);
    }

    /// <summary>ESC / 模式切换时清连线状态（点选与橡皮筋两条路径共用）。</summary>
    public void ClearLinkState()
    {
        if (_linkSourceNode is { } previous)
            previous.IsLinkSource = false;
        _linkSourceNode = null;
        _linkSourceChannelIndex = -1;
        IsChooseChannelVisible = false;
        LinkCandidateChannels.Clear();
        IsWireDragging = false;
        _wireSourceNode = null;
        _pendingWireTarget = null;
        foreach (var node in Nodes)
            node.IsLinkTarget = false;
        LinkHint = IsLinkMode ? "连线模式：点源/目标，或按住锚点拖出连线" : "";
    }

    [RelayCommand]
    private void CancelLink() => ClearLinkState();

    [RelayCommand]
    private void SelectLink(DesignerLinkViewModel link)
    {
        SelectedLink = link;
        SetSelection(System.Linq.Enumerable.Empty<DesignerNodeViewModel>());
    }

    // ── 橡皮筋接线（与点选状态机共存的另一条路径）────────────────
    // 连线模式内按住锚点拖出预览线：BeginWire（源锚点）→ UpdateWire（预览跟鼠标 + 目标高亮）
    // → EndWire（落点：非设备源直接成线；设备源 → 底部通道选择器，选定后成线）。
    // 点选路径（NodeClick）保留为无障碍备选；ESC 经 ClearLinkState 同时取消两条路径。

    /// <summary>锚点按下：开始橡皮筋（源锚点坐标由 code-behind 从节点几何计算）。</summary>
    public void BeginWire(DesignerNodeViewModel node, double anchorX, double anchorY)
    {
        if (!IsLinkMode)
            return;
        ClearLinkState();
        _wireSourceNode = node;
        IsWireDragging = true;
        WireX1 = anchorX;
        WireY1 = anchorY;
        WireX2 = anchorX;
        WireY2 = anchorY;
        LinkHint = "拖到目标节点松开（ESC 取消）";
    }

    /// <summary>橡皮筋移动：更新预览端点 + 命中目标高亮。</summary>
    public void UpdateWire(double x, double y)
    {
        if (!IsWireDragging)
            return;
        WireX2 = x;
        WireY2 = y;
        var target = HitNode(x, y, _wireSourceNode);
        foreach (var node in Nodes)
            node.IsLinkTarget = ReferenceEquals(node, target);
        if (target is not null)
            LinkHint = $"松开以连接到「{target.Label}」";
    }

    /// <summary>橡皮筋结束：落点在目标上 → 成线（设备源先选通道）；否则取消。</summary>
    public void EndWire(double x, double y, bool canceled)
    {
        if (!IsWireDragging)
            return;
        var source = _wireSourceNode!;
        IsWireDragging = false;
        _wireSourceNode = null;
        foreach (var node in Nodes)
            node.IsLinkTarget = false;
        if (canceled)
        {
            _pendingWireTarget = null;
            ClearLinkState();
            return;
        }

        var target = HitNode(x, y, source);
        if (target is null)
        {
            LinkHint = "未落在目标节点上，已取消";
            return;
        }

        if (target == source)
        {
            LinkHint = "不能连接到自身";
            return;
        }

        if (source.Kind == TopologyNodeKind.Device)
        {
            // 设备源：落点后选通道（底部通道面板），ChooseLinkChannel 见到 _pendingWireTarget 即成线
            var sn = (source.DeviceSn ?? "").Trim();
            if (!_channelCountBySn.TryGetValue(sn, out var count) || count <= 0)
            {
                LinkHint = "该设备没有通道（WBA/WM/自定义或未加载设备清单），不能作为通道源";
                return;
            }
            _linkSourceNode = source;
            source.IsLinkSource = true;
            _pendingWireTarget = target;
            LinkCandidateChannels.Clear();
            for (var i = 0; i < count; i++)
                LinkCandidateChannels.Add($"CH{i + 1}");
            IsChooseChannelVisible = true;
            LinkHint = $"选择 {source.DeviceSn} 的源通道，完成到「{target.Label}」的连线";
        }
        else
        {
            _linkSourceNode = source;
            _linkSourceChannelIndex = -1;
            CompleteLinkTo(target);
        }
    }

    /// <summary>画布坐标命中节点（机柜用 Frame 几何；排除源节点）。</summary>
    private DesignerNodeViewModel? HitNode(double x, double y, DesignerNodeViewModel? exclude)
    {
        // 后添加的节点在上层，倒序命中与视觉一致
        for (var i = Nodes.Count - 1; i >= 0; i--)
        {
            var n = Nodes[i];
            if (ReferenceEquals(n, exclude))
                continue;
            var nx = n.Kind == TopologyNodeKind.Rack ? n.FrameX : n.X;
            var ny = n.Kind == TopologyNodeKind.Rack ? n.FrameY : n.Y;
            var nw = n.Kind == TopologyNodeKind.Rack ? n.FrameW : n.Width;
            var nh = n.Kind == TopologyNodeKind.Rack ? n.FrameH : n.Height;
            if (x >= nx && x < nx + nw && y >= ny && y < ny + nh)
                return n;
        }
        return null;
    }

    // ── 属性联动（节点属性编辑 → 脏标记 + 校验刷新）──────────

    /// <summary>SetSelection 内部赋值护栏（防递归重建多选集合）。</summary>
    private bool _syncingSelection;

    partial void OnSelectedNodeChanged(DesignerNodeViewModel? oldValue, DesignerNodeViewModel? newValue)
    {
        if (_syncingSelection)
            return;
        // 选择不变量：外部直接赋值 SelectedNode（测试/上下文菜单等）→ 自动同步为单选，
        // 否则 DeleteSelection 等会读到陈旧的多选集合（真实踩坑：误删非目标节点）
        if (newValue is not null)
            SetSelection(new[] { newValue });
        else if (SelectedNodes.Count > 0)
            SetSelection(Array.Empty<DesignerNodeViewModel>());
    }

    private void OnNodePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DesignerNodeViewModel.DeviceType))
        {
            // 改类型：SN 候选按新类型重过滤 + 元件面板合并文档中的自定义类型
            if (sender is DesignerNodeViewModel typedNode)
                UpdateSnCandidates(typedNode);
            RefreshDeviceTypePalette();
        }

        if (e.PropertyName is nameof(DesignerNodeViewModel.DeviceSn) or nameof(DesignerNodeViewModel.Label)
            or nameof(DesignerNodeViewModel.PortCount) or nameof(DesignerNodeViewModel.ContainerId)
            or nameof(DesignerNodeViewModel.DeviceType))
        {
            RecordPropertyEdit(sender as DesignerNodeViewModel, e.PropertyName);
            if (e.PropertyName == nameof(DesignerNodeViewModel.DeviceSn))
                RefreshUnplacedDevices();
            MarkDirty();
            LayoutAllRacks();
            RefreshValidation();
        }
        else if (e.PropertyName is nameof(DesignerNodeViewModel.X) or nameof(DesignerNodeViewModel.Y))
        {
            MarkDirty();
            LayoutAllRacks();
        }
    }
}
