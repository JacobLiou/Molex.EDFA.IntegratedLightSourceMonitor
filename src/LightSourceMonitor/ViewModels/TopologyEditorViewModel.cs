using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LightSourceMonitor.Models;
using LightSourceMonitor.Services.Channels;
using LightSourceMonitor.Services.Config;
using LightSourceMonitor.Services.Localization;
using LightSourceMonitor.Services.Topology;
using Microsoft.Extensions.Options;
using Serilog;

namespace LightSourceMonitor.ViewModels;

/// <summary>
/// 编辑器节点（可变工作副本）：坐标拖动网格吸附由 <see cref="TopologyEditorViewModel"/> 驱动。
/// 尺寸常量与运行视图 <see cref="TopologyNodeViewModel"/> 一致，保证编辑与运行视觉一致。
/// </summary>
public partial class TopologyNodeEditViewModel : ObservableObject
{
    private readonly Dictionary<string, int> _channelCountBySn;

    public TopologyNodeEditViewModel(Dictionary<string, int> channelCountBySn)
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

    /// <summary>设备通道数（高度估算；SN 变更时随 _channelCountBySn 刷新）。</summary>
    [ObservableProperty] private int _channelCount;

    partial void OnDeviceSnChanged(string value)
    {
        ChannelCount = _channelCountBySn.TryGetValue(value.Trim(), out var count) ? count : 0;
        OnPropertyChanged(nameof(Height));
    }

    public double Width => Kind switch
    {
        TopologyNodeKind.Device => TopologyNodeViewModel.DeviceWidth,
        TopologyNodeKind.Splitter => TopologyNodeViewModel.SplitterWidth,
        TopologyNodeKind.Station => TopologyNodeViewModel.StationWidth,
        _ => TopologyNodeViewModel.RackWidth
    };

    public double Height => Kind switch
    {
        TopologyNodeKind.Device => TopologyNodeViewModel.DeviceHeaderHeight
            + TopologyNodeViewModel.DeviceChipRowHeight * ((ChannelCount + 7) / 8),
        TopologyNodeKind.Splitter => TopologyNodeViewModel.SplitterHeight,
        TopologyNodeKind.Station => TopologyNodeViewModel.StationHeight,
        _ => TopologyNodeViewModel.RackHeight
    };
}

/// <summary>编辑器光路边（对象引用保证拖动时端点跟随）。</summary>
public partial class TopologyLinkEditViewModel : ObservableObject
{
    /// <summary>源节点（通道源 = 设备节点；节点源 = 上游图元）。</summary>
    public TopologyNodeEditViewModel FromNode { get; init; } = null!;

    /// <summary>通道下标；-1 = 节点源。</summary>
    public int FromChannelIndex { get; init; } = -1;

    public TopologyNodeEditViewModel ToNode { get; init; } = null!;

    [ObservableProperty] private bool _isSelected;

    /// <summary>节点移动时端点绑定全量刷新（级联通知由 Attach 挂接）。</summary>
    internal void Attach()
    {
        foreach (var node in new[] { FromNode, ToNode })
        {
            node.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(TopologyNodeEditViewModel.X) or nameof(TopologyNodeEditViewModel.Y))
                    OnPropertyChanged(string.Empty);
            };
        }
    }

    public double X1 => FromNode.X + FromNode.Width;
    public double Y1 => FromNode.Y + TopologyNodeViewModel.DeviceHeaderHeight / 2
        + (FromChannelIndex < 0 ? 0 : FromChannelIndex) * TopologyNodeViewModel.DeviceChipRowHeight / 8;
    public double X2 => ToNode.X;
    public double Y2 => ToNode.Y + ToNode.Height / 2;

    public string ToolTipText => FromChannelIndex >= 0
        ? $"{FromNode.DeviceSn} CH{FromChannelIndex + 1} → {ToNode.Label}"
        : $"{FromNode.Label} → {ToNode.Label}";
}

/// <summary>
/// 场站设计器（工程态）：对配置工作副本的增删改/拖动/连线，保存时校验 + 原子写盘 + 回调热重建。
/// 只写 config/TopologyConfig.json，永不触碰硬件（红线 1）。
/// </summary>
public partial class TopologyEditorViewModel : ObservableObject
{
    private const double GridSnap = 10;
    private const double CanvasMargin = 60;

    private readonly DriverSettings _driverSettings;
    private readonly IRuntimeJsonConfigService _configService;
    private readonly Action<TopologySettings> _onSaved;
    private readonly Action _onCancelled;
    private readonly Dictionary<string, int> _channelCountBySn = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _siteName;

    private TopologyNodeEditViewModel? _linkSourceNode;
    private int _linkSourceChannelIndex = -1;
    private int _nodeSeq;

    public ObservableCollection<TopologyNodeEditViewModel> Nodes { get; } = new();
    public ObservableCollection<TopologyLinkEditViewModel> Links { get; } = new();

    /// <summary>设备 SN 候选（属性面板下拉，来自采集域——从源头杜绝悬空引用）。</summary>
    public List<string> DeviceSnCandidates { get; }

    [ObservableProperty] private TopologyNodeEditViewModel? _selectedNode;
    [ObservableProperty] private TopologyLinkEditViewModel? _selectedLink;
    [ObservableProperty] private bool _isLinkMode;
    [ObservableProperty] private bool _isChooseChannelVisible;
    [ObservableProperty] private string _linkHint = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _validationSummary = "";
    [ObservableProperty] private bool _hasValidationErrors;
    [ObservableProperty] private double _graphWidth = 800;
    [ObservableProperty] private double _graphHeight = 600;

    /// <summary>连线源选择面板：当前设备的通道列表（"CH{index+1} 名称"）。</summary>
    public ObservableCollection<string> LinkCandidateChannels { get; } = new();

    public TopologyEditorViewModel(
        TopologySettings source,
        IOptions<DriverSettings> driverOptions,
        IChannelCatalog channelCatalog,
        IRuntimeJsonConfigService configService,
        Action<TopologySettings> onSaved,
        Action onCancelled)
    {
        _driverSettings = driverOptions.Value;
        _configService = configService;
        _onSaved = onSaved;
        _onCancelled = onCancelled;
        _siteName = source.SiteName;

        foreach (var g in channelCatalog.GetAllChannels().GroupBy(c => c.DeviceSN, StringComparer.OrdinalIgnoreCase))
            _channelCountBySn[g.Key] = g.Count();

        DeviceSnCandidates = _driverSettings.GetEffectiveDevices().Select(d => d.DeviceSN)
            .Concat(_driverSettings.GetEffectiveWbaDevices().Select(d => d.DeviceSN))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var node in source.Nodes)
        {
            var vm = new TopologyNodeEditViewModel(_channelCountBySn)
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
            vm.PropertyChanged += OnNodePropertyChangedForValidation;
            Nodes.Add(vm);
        }

        var nodeById = Nodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var link in source.Links)
        {
            TopologyNodeEditViewModel? fromNode = null;
            TopologyNodeEditViewModel? toNode = null;

            if (!string.IsNullOrWhiteSpace(link.FromDeviceSn))
                fromNode = Nodes.FirstOrDefault(n => n.Kind == TopologyNodeKind.Device
                    && string.Equals(n.DeviceSn, link.FromDeviceSn, StringComparison.OrdinalIgnoreCase));
            if (fromNode is null && !string.IsNullOrWhiteSpace(link.FromNodeId))
                nodeById.TryGetValue(link.FromNodeId, out fromNode);

            if (!string.IsNullOrWhiteSpace(link.ToNodeId))
                nodeById.TryGetValue(link.ToNodeId, out toNode);

            if (fromNode is null || toNode is null)
                continue;

            var linkVm = new TopologyLinkEditViewModel
            {
                FromNode = fromNode,
                FromChannelIndex = string.IsNullOrWhiteSpace(link.FromDeviceSn) ? -1 : link.FromChannelIndex,
                ToNode = toNode
            };
            linkVm.Attach();
            Links.Add(linkVm);
        }

        Nodes.CollectionChanged += (_, _) => RecomputeCanvasExtent();
        Links.CollectionChanged += (_, _) => RecomputeCanvasExtent();
        RecomputeCanvasExtent();
        RefreshValidation();
    }

    // ── 画布 / 校验 ────────────────────────────────────────────

    private void RecomputeCanvasExtent()
    {
        GraphWidth = Math.Max(800, Nodes.Count == 0 ? 0 : Nodes.Max(n => n.X + n.Width) + CanvasMargin);
        GraphHeight = Math.Max(600, Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Y + n.Height) + CanvasMargin);
    }

    private void RefreshValidation()
    {
        var result = ExportSettings().Validate(_driverSettings);
        HasValidationErrors = !result.IsValid;
        ValidationSummary = result.Errors.Count > 0
            ? string.Join("; ", result.Errors.Take(3)) + (result.Errors.Count > 3 ? " …" : "")
            : (result.Warnings.Count > 0 ? $"✓ ({result.Warnings.Count} 提示)" : "✓");
    }

    // ── 元件添加 / 删除 ────────────────────────────────────────

    private string NextNodeId(TopologyNodeKind kind) => $"{kind.ToString().ToLowerInvariant()}-{_nodeSeq++}";

    [RelayCommand]
    private void AddNode(string kindName)
    {
        var kind = Enum.TryParse<TopologyNodeKind>(kindName, true, out var parsed) ? parsed : TopologyNodeKind.Station;
        var offset = (Nodes.Count % 6) * GridSnap * 2;

        var node = new TopologyNodeEditViewModel(_channelCountBySn)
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

        node.PropertyChanged += OnNodePropertyChangedForValidation;
        Nodes.Add(node);
        SelectedNode = node;
        SelectedLink = null;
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

        RefreshValidation();
    }

    // ── 拖动（Thumb 事件由页面 code-behind 转发，网格吸附）──────

    public void BeginDrag(TopologyNodeEditViewModel node)
    {
        SelectedNode = node;
        SelectedLink = null;
    }

    public void Drag(TopologyNodeEditViewModel node, double deltaX, double deltaY)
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
            LinkHint = L10n.Get("Topology.EditLinkHintStart");
    }

    /// <summary>连线模式外：普通点击 = 选中（属性面板）；连线模式内：驱动状态机。</summary>
    [RelayCommand]
    private void NodeClick(TopologyNodeEditViewModel node)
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
                var sn = node.DeviceSn.Trim();
                if (_channelCountBySn.TryGetValue(sn, out var count) && count > 0)
                {
                    for (var i = 0; i < count; i++)
                        LinkCandidateChannels.Add($"CH{i + 1}");
                    IsChooseChannelVisible = true;
                    LinkHint = L10n.Get("Topology.EditLinkHintChannel");
                }
                else
                {
                    // 设备无通道（WBA/未知）——不允许作为通道源
                    _linkSourceNode = null;
                    LinkHint = L10n.Get("Topology.EditLinkHintNoChannel");
                }
            }
            else
            {
                _linkSourceNode = node;
                node.IsLinkSource = true;
                LinkHint = L10n.GetFormat("Topology.EditLinkHintTarget", node.Label);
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
        LinkHint = L10n.GetFormat("Topology.EditLinkHintTarget", _linkSourceNode.Label);
    }

    private void CompleteLinkTo(TopologyNodeEditViewModel target)
    {
        var source = _linkSourceNode!;
        if (source == target)
        {
            LinkHint = L10n.Get("Topology.EditLinkHintSelf");
            return;
        }

        var exists = Links.Any(l => l.FromNode == source && l.ToNode == target
            && l.FromChannelIndex == _linkSourceChannelIndex);
        if (!exists)
        {
            var link = new TopologyLinkEditViewModel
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
        LinkHint = IsLinkMode ? L10n.Get("Topology.EditLinkHintStart") : "";
    }

    [RelayCommand]
    private void CancelLink() => ClearLinkState();

    [RelayCommand]
    private void SelectLink(TopologyLinkEditViewModel link)
    {
        SelectedLink = link;
        SelectedNode = null;
    }

    // ── 属性联动（节点属性编辑 → 校验刷新；构造时统一挂接，避免叠加订阅）──

    partial void OnSelectedNodeChanged(TopologyNodeEditViewModel? oldValue, TopologyNodeEditViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;
    }

    private void OnNodePropertyChangedForValidation(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TopologyNodeEditViewModel.DeviceSn) or nameof(TopologyNodeEditViewModel.Label)
            or nameof(TopologyNodeEditViewModel.PortCount))
        {
            RefreshValidation();
        }
    }

    // ── 保存 / 取消 ────────────────────────────────────────────

    public TopologySettings ExportSettings() => new()
    {
        Version = 2,
        SiteName = _siteName,
        Nodes = Nodes.Select(n => new TopologyNodeSettings
        {
            Id = n.Id,
            Kind = n.Kind,
            X = n.X,
            Y = n.Y,
            Label = n.Label,
            DeviceSn = n.DeviceSn.Trim(),
            ContainerId = n.ContainerId.Trim(),
            PortCount = n.PortCount
        }).ToList(),
        Links = Links.Select(l => new TopologyLinkSettings
        {
            FromDeviceSn = l.FromChannelIndex >= 0 ? l.FromNode.DeviceSn.Trim() : "",
            FromChannelIndex = Math.Max(0, l.FromChannelIndex),
            FromNodeId = l.FromChannelIndex >= 0 ? "" : l.FromNode.Id,
            ToNodeId = l.ToNode.Id
        }).ToList()
    };

    [RelayCommand]
    private async Task SaveAsync()
    {
        var settings = ExportSettings();
        var validation = settings.Validate(_driverSettings);
        if (!validation.IsValid)
        {
            HasValidationErrors = true;
            ValidationSummary = string.Join("; ", validation.Errors.Take(3));
            StatusText = L10n.Get("Topology.EditSaveBlocked");
            return;
        }

        try
        {
            StatusText = L10n.Get("Topology.EditSaving");
            await _configService.SaveTopologyAsync(settings);
            Log.Information("Topology saved by editor: nodes={Nodes}, links={Links}", settings.Nodes.Count, settings.Links.Count);
            _onSaved(settings);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save topology config from editor");
            StatusText = L10n.GetFormat("Topology.EditSaveFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void Cancel() => _onCancelled();
}
