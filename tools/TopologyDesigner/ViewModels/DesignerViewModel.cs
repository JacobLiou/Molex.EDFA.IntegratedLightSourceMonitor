using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using TopologyDesigner.Contract;

namespace TopologyDesigner.ViewModels;

/// <summary>
/// 编辑器节点（可变工作副本）。尺寸常量与主程序 TopologyNodeViewModel 一致，保证编辑与运行视觉一致。
/// </summary>
public partial class DesignerNodeViewModel : ObservableObject
{
    private const double DeviceWidth = 300;
    private const double DeviceHeaderHeight = 48;
    private const double DeviceChipRowHeight = 34;
    private const double SplitterWidth = 120;
    private const double SplitterHeight = 64;
    private const double StationWidth = 150;
    private const double StationHeight = 48;
    private const double RackWidth = 176;
    private const double RackHeight = 196;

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
    [ObservableProperty] private string _containerId = "";
    [ObservableProperty] private int _portCount;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isLinkSource;

    public string KindText => Kind.ToString();

    /// <summary>设备通道数（高度估算；SN 变更时随通道表刷新）。</summary>
    [ObservableProperty] private int _channelCount;

    partial void OnDeviceSnChanged(string? value)
    {
        // WPF ComboBox SelectedItem 双向绑定在值不在候选列表时会回写 null（空设备清单场景）——防御
        ChannelCount = _channelCountBySn.TryGetValue((value ?? "").Trim(), out var count) ? count : 0;
        OnPropertyChanged(nameof(Height));
    }

    public double Width => Kind switch
    {
        TopologyNodeKind.Device => DeviceWidth,
        TopologyNodeKind.Splitter => SplitterWidth,
        TopologyNodeKind.Station => StationWidth,
        _ => RackWidth
    };

    public double Height => Kind switch
    {
        TopologyNodeKind.Device => DeviceHeaderHeight + DeviceChipRowHeight * ((ChannelCount + 7) / 8),
        TopologyNodeKind.Splitter => SplitterHeight,
        TopologyNodeKind.Station => StationHeight,
        _ => RackHeight
    };
}

/// <summary>编辑器光路边（对象引用保证拖动时端点跟随）。</summary>
public partial class DesignerLinkViewModel : ObservableObject
{
    private const double DeviceHeaderHeight = 48;
    private const double DeviceChipRowHeight = 34;

    public DesignerNodeViewModel FromNode { get; init; } = null!;

    /// <summary>通道下标；-1 = 节点源。</summary>
    public int FromChannelIndex { get; init; } = -1;

    public DesignerNodeViewModel ToNode { get; init; } = null!;

    [ObservableProperty] private bool _isSelected;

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

    public double X1 => FromNode.X + FromNode.Width;
    public double Y1 => FromNode.Y + DeviceHeaderHeight / 2
        + (FromChannelIndex < 0 ? 0 : FromChannelIndex) * DeviceChipRowHeight / 8;
    public double X2 => ToNode.X;
    public double Y2 => ToNode.Y + ToNode.Height / 2;

    public string ToolTipText => FromChannelIndex >= 0
        ? $"{FromNode.DeviceSn} CH{FromChannelIndex + 1} → {ToNode.Label}"
        : $"{FromNode.Label} → {ToNode.Label}";
}

/// <summary>
/// 场站设计器主 ViewModel：对布局文件工作副本的增删改/拖动/连线，保存时校验 + 原子写盘。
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

    public ObservableCollection<DesignerNodeViewModel> Nodes { get; } = new();
    public ObservableCollection<DesignerLinkViewModel> Links { get; } = new();

    /// <summary>设备 SN 候选（属性面板下拉——从源头杜绝悬空引用；未加载设备清单时为空）。</summary>
    public List<string> DeviceSnCandidates { get; private set; } = new();

    /// <summary>机柜归属候选（"" = 不归属任何机柜）。</summary>
    public ObservableCollection<string> RackCandidates { get; } = new();

    /// <summary>连线源选择面板：当前设备的通道列表（"CH{index+1}"）。</summary>
    public ObservableCollection<string> LinkCandidateChannels { get; } = new();

    [ObservableProperty] private string _siteName = "";
    [ObservableProperty] private string? _topologyFilePath;
    [ObservableProperty] private string? _driverSourcePath;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private DesignerNodeViewModel? _selectedNode;
    [ObservableProperty] private DesignerLinkViewModel? _selectedLink;
    [ObservableProperty] private bool _isLinkMode;
    [ObservableProperty] private bool _isChooseChannelVisible;
    [ObservableProperty] private string _linkHint = "";
    [ObservableProperty] private string _statusText = "就绪";
    [ObservableProperty] private string _validationSummary = "";
    [ObservableProperty] private bool _hasValidationErrors;
    [ObservableProperty] private double _graphWidth = 800;
    [ObservableProperty] private double _graphHeight = 600;

    public DesignerViewModel()
    {
        Nodes.CollectionChanged += (_, _) => { RecomputeCanvasExtent(); MarkDirty(); };
        Links.CollectionChanged += (_, _) => { RecomputeCanvasExtent(); MarkDirty(); };
        RefreshRackCandidates();
        RefreshValidation();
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
        SelectedNode = null;
        SelectedLink = null;
        RefreshRackCandidates();
        RecomputeCanvasExtent();
        RefreshValidation();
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

        foreach (var node in settings.Nodes)
        {
            var vm = new DesignerNodeViewModel(_channelCountBySn)
            {
                Id = string.IsNullOrWhiteSpace(node.Id) ? NextNodeId(node.Kind) : node.Id,
                Kind = node.Kind,
                X = node.X,
                Y = node.Y,
                Label = node.Label,
                DeviceSn = node.DeviceSn,
                ContainerId = node.ContainerId,
                PortCount = node.PortCount,
                ChannelCount = _channelCountBySn.TryGetValue(node.DeviceSn, out var count) ? count : 0
            };
            vm.PropertyChanged += OnNodePropertyChanged;
            Nodes.Add(vm);
        }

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

        SelectedNode = null;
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

        // 已摆放设备的通道数随新清单刷新（高度估算）
        foreach (var node in Nodes.Where(n => n.Kind == TopologyNodeKind.Device))
            node.ChannelCount = _channelCountBySn.TryGetValue(node.DeviceSn, out var count) ? count : 0;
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

    private void SaveToFile(string path)
    {
        var settings = ExportSettings();
        var validation = settings.Validate(CurrentDirectory);
        if (!validation.IsValid)
        {
            HasValidationErrors = true;
            ValidationSummary = string.Join("; ", validation.Errors.Take(3));
            StatusText = "校验未通过，保存被阻止";
            return;
        }

        try
        {
            TopologyJson.Save(path, settings);
            TopologyFilePath = path;
            IsDirty = false;
            StatusText = $"已保存 {Path.GetFileName(path)}（节点 {settings.Nodes.Count}，连线 {settings.Links.Count}）";
        }
        catch (Exception ex)
        {
            StatusText = $"保存失败：{ex.Message}";
        }
    }

    /// <summary>当前设备清单快照（校验用；未加载则为空目录——SN 引用只降级为警告）。</summary>
    private TopologyDeviceDirectory CurrentDirectory { get; set; } = TopologyDeviceDirectory.Empty;

    public TopologySettings ExportSettings() => new()
    {
        Version = 2,
        SiteName = SiteName.Trim(),
        Nodes = Nodes.Select(n => new TopologyNodeSettings
        {
            Id = n.Id,
            Kind = n.Kind,
            X = n.X,
            Y = n.Y,
            Label = n.Label ?? "",
            DeviceSn = n.DeviceSn?.Trim() ?? "",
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

    // ── 画布 / 校验 / 脏标记 ──────────────────────────────────

    private void MarkDirty()
    {
        if (!_suppressDirty)
            IsDirty = true;
    }

    partial void OnSiteNameChanged(string value) => MarkDirty();

    private void RecomputeCanvasExtent()
    {
        GraphWidth = Math.Max(800, Nodes.Count == 0 ? 0 : Nodes.Max(n => n.X + n.Width) + CanvasMargin);
        GraphHeight = Math.Max(600, Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Y + n.Height) + CanvasMargin);
    }

    private void RefreshValidation()
    {
        var result = ExportSettings().Validate(CurrentDirectory);
        HasValidationErrors = !result.IsValid;
        ValidationSummary = result.Errors.Count > 0
            ? string.Join("; ", result.Errors.Take(3)) + (result.Errors.Count > 3 ? " …" : "")
            : (result.Warnings.Count > 0 ? $"✓（{result.Warnings.Count} 提示）" : "✓");
    }

    private void RefreshRackCandidates()
    {
        RackCandidates.Clear();
        RackCandidates.Add("");
        foreach (var rack in Nodes.Where(n => n.Kind == TopologyNodeKind.Rack))
            RackCandidates.Add(rack.Id);
    }

    // ── 元件添加 / 删除 ────────────────────────────────────────

    private string NextNodeId(TopologyNodeKind kind) => $"{kind.ToString().ToLowerInvariant()}-{_nodeSeq++}";

    [RelayCommand]
    private void AddNode(string kindName)
    {
        var kind = Enum.TryParse<TopologyNodeKind>(kindName, true, out var parsed) ? parsed : TopologyNodeKind.Station;
        var offset = (Nodes.Count % 6) * GridSnap * 2;

        var node = new DesignerNodeViewModel(_channelCountBySn)
        {
            Id = NextNodeId(kind),
            Kind = kind,
            X = Snap(160 + offset),
            Y = Snap(80 + offset)
        };

        if (kind == TopologyNodeKind.Device)
            node.DeviceSn = DeviceSnCandidates.FirstOrDefault() ?? "";
        if (kind == TopologyNodeKind.Splitter)
            node.PortCount = 8;

        node.PropertyChanged += OnNodePropertyChanged;
        Nodes.Add(node);
        SelectedNode = node;
        SelectedLink = null;
        RefreshRackCandidates();
        RefreshValidation();
    }

    [RelayCommand]
    private void DeleteSelection()
    {
        if (SelectedLink is { } link)
        {
            Links.Remove(link);
            SelectedLink = null;
        }
        else if (SelectedNode is { } node)
        {
            // 删除节点同时删除端点引用它的所有连线
            foreach (var attached in Links.Where(l => l.FromNode == node || l.ToNode == node).ToList())
                Links.Remove(attached);
            Nodes.Remove(node);
            SelectedNode = null;
        }

        RefreshRackCandidates();
        RefreshValidation();
    }

    // ── 拖动（Thumb 事件由窗口 code-behind 转发，网格吸附）──────

    public void BeginDrag(DesignerNodeViewModel node)
    {
        SelectedNode = node;
        SelectedLink = null;
    }

    public void Drag(DesignerNodeViewModel node, double deltaX, double deltaY)
    {
        node.X = Math.Max(0, Snap(node.X + deltaX));
        node.Y = Math.Max(0, Snap(node.Y + deltaY));
        RecomputeCanvasExtent();
    }

    private static double Snap(double value) => Math.Round(value / GridSnap) * GridSnap;

    // ── 连线状态机 ─────────────────────────────────────────────

    [RelayCommand]
    private void ToggleLinkMode()
    {
        IsLinkMode = !IsLinkMode;
        ClearLinkState();
        if (IsLinkMode)
            LinkHint = "连线模式：先点源（设备 = 选通道）";
    }

    /// <summary>连线模式外：普通点击 = 选中（属性面板）；连线模式内：驱动状态机。</summary>
    [RelayCommand]
    private void NodeClick(DesignerNodeViewModel node)
    {
        if (!IsLinkMode)
        {
            SelectedNode = node;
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
                    // 设备无通道（WBA/未知/未加载清单）——不允许作为通道源
                    _linkSourceNode = null;
                    LinkHint = "该设备没有通道（WBA/未加载设备清单），不能作为通道源";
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
            var link = new DesignerLinkViewModel
            {
                FromNode = source,
                FromChannelIndex = _linkSourceChannelIndex,
                ToNode = target
            };
            link.Attach();
            Links.Add(link);
        }

        ClearLinkState();
        RefreshValidation();
    }

    /// <summary>ESC / 模式切换时清连线状态。</summary>
    public void ClearLinkState()
    {
        if (_linkSourceNode is { } previous)
            previous.IsLinkSource = false;
        _linkSourceNode = null;
        _linkSourceChannelIndex = -1;
        IsChooseChannelVisible = false;
        LinkCandidateChannels.Clear();
        LinkHint = IsLinkMode ? "连线模式：先点源（设备 = 选通道）" : "";
    }

    [RelayCommand]
    private void CancelLink() => ClearLinkState();

    [RelayCommand]
    private void SelectLink(DesignerLinkViewModel link)
    {
        SelectedLink = link;
        SelectedNode = null;
    }

    // ── 属性联动（节点属性编辑 → 脏标记 + 校验刷新）──────────

    partial void OnSelectedNodeChanged(DesignerNodeViewModel? oldValue, DesignerNodeViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;
    }

    private void OnNodePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DesignerNodeViewModel.DeviceSn) or nameof(DesignerNodeViewModel.Label)
            or nameof(DesignerNodeViewModel.PortCount) or nameof(DesignerNodeViewModel.ContainerId))
        {
            MarkDirty();
            RefreshValidation();
        }
        else if (e.PropertyName is nameof(DesignerNodeViewModel.X) or nameof(DesignerNodeViewModel.Y))
        {
            MarkDirty();
        }
    }
}
