using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;
using Polyline = System.Windows.Shapes.Polyline;
using TopologyDesigner.ViewModels;
using LightSourceMonitor.Services.Topology;
using TopologyDesigner.Contract;

namespace TopologyDesigner;

public partial class MainWindow : Window
{
    private readonly DesignerViewModel _viewModel = new();

    /// <summary>自测模式：关闭时不弹未保存确认（合成拖拽必然置脏）。</summary>
    internal bool SelfTestMode { get; set; }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.SaveFeedback += OnSaveFeedback;

        // 启动参数：[布局JSON路径]（可选，-- 开头的是模式开关如 --selftest）——直接打开指定布局
        var layoutPath = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        App.Log($"layout arg: '{layoutPath}' exists={layoutPath is not null && File.Exists(layoutPath)} cwd={Environment.CurrentDirectory}");
        if (layoutPath is not null && File.Exists(layoutPath))
            _viewModel.OpenFile(layoutPath);
    }

    /// <summary>Delete 删除所选；ESC 取消；Ctrl+S 保存；Ctrl+Z/Y 撤销重做；Ctrl+D 复制；方向键微调。</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+D 复制所选节点
        if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_viewModel.SelectedNode is { } dupTarget)
                _viewModel.DuplicateNode(dupTarget);
            e.Handled = true;
            return;
        }

        // 方向键微调（文本编辑态让位给输入框；Shift = 大步长 50px）
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            if (Keyboard.FocusedElement is TextBoxBase)
                return; // 编辑 Label/SN/机房名时，方向键归文本编辑器
            if (_viewModel.SelectedNode is not { } nudgeTarget)
                return;
            var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 50.0 : 10.0;
            var (dx, dy) = e.Key switch
            {
                Key.Up => (0.0, -step),
                Key.Down => (0.0, step),
                Key.Left => (-step, 0.0),
                _ => (step, 0.0)
            };
            _viewModel.NudgeNode(nudgeTarget, dx, dy);
            e.Handled = true;
            return;
        }

        // 空格进入平移模式（文本编辑态让位）
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBoxBase)
        {
            _spacePan = true;
            EditCanvas.Cursor = Cursors.Hand;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            _viewModel.DeleteSelectionCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_pendingPlace is not null)
            {
                _pendingPlace = null;
                _viewModel.ClearDropTargets();
                Mouse.Capture(null);
            }
            if (_viewModel.IsLinkMode)
                _viewModel.ClearLinkState();
            Mouse.Capture(null); // 若正在橡皮筋，释放捕获
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel.SaveCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel.UndoCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel.RedoCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>空格松开：退出平移模式（若正在拖拽平移则结束）。</summary>
    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space)
            return;
        _spacePan = false;
        _panStart = null;
        EditCanvas.Cursor = null;
        Mouse.Capture(null);
    }

    // ── 节点交互（Thumb 拖动转发）──────────────────────────────
    // 实现契约：不能给 Thumb 挂 MouseBinding LeftClick——InputBinding 匹配会把事件标记 Handled，
    // Thumb 类处理器收不到 MouseLeftButtonDown，拖拽永不启动。点击语义统一由 DragStarted 承担
    // （Thumb 在鼠标按下即触发 DragStarted）：普通模式 = 选中并可拖；连线模式 = 驱动连线状态机。

    private void EditNode_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb { DataContext: DesignerNodeViewModel node })
            return;

        if (_viewModel.IsLinkMode)
        {
            _viewModel.NodeClickCommand.Execute(node);
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            _viewModel.ToggleInSelection(node); // Ctrl+点击 = 加选/减选（不进入拖拽）
            return;
        }

        _viewModel.BeginDrag(node);
    }

    private void EditNode_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_viewModel.IsLinkMode)
            return;

        if (sender is not Thumb { DataContext: DesignerNodeViewModel node })
            return;

        if (node.Kind == TopologyNodeKind.Rack)
            _viewModel.DragRack(node, e.HorizontalChange, e.VerticalChange);
        else
            _viewModel.Drag(node, e.HorizontalChange, e.VerticalChange);
    }

    /// <summary>拖拽结束：解除机柜框的"排除被拖设备"标记并全量重算（把设备包进最终归属的机柜）。</summary>
    private void EditNode_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _viewModel.EndDrag();
    }

    private void EditLink_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Shapes.Line { DataContext: DesignerLinkViewModel link })
            _viewModel.SelectLinkCommand.Execute(link);
    }

    // ── 右键菜单（节点复制/删除、连线删除）─────────────────────────────

    private void NodeContext_Duplicate(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: DesignerNodeViewModel node })
            _viewModel.DuplicateNode(node);
    }

    private void NodeContext_Delete(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: DesignerNodeViewModel node })
        {
            _viewModel.SelectedNode = node;
            _viewModel.DeleteSelectionCommand.Execute(null);
        }
    }

    private void LinkContext_Delete(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: DesignerLinkViewModel link })
        {
            _viewModel.SelectLinkCommand.Execute(link);
            _viewModel.DeleteSelectionCommand.Execute(null);
        }
    }

    // ── 底图选择 / 清除 ────────────────────────────────────────────

    private void Background_Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择机房底图（照片描摹）",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
            _viewModel.SetBackground(dialog.FileName);
    }

    private void Background_Clear(object sender, RoutedEventArgs e) => _viewModel.ClearBackground();

    private void BusinessTemplate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BusinessTemplateDialog(_viewModel) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Preview is not { } preview)
            return;

        if (_viewModel.ApplyBusinessTemplate(preview) > 0)
            ShowToast(_viewModel.StatusText);
    }

    private void BatchCreate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BatchCreateDialog { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        var created = _viewModel.BatchCreateNodes(
            dialog.Kind,
            dialog.NamePrefix,
            dialog.StartNumber,
            dialog.Count,
            dialog.PortCount,
            dialog.Layout);
        if (created > 0)
            ShowToast(_viewModel.StatusText);
    }

    private void BatchPlace_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.UnplacedDevices.Count == 0)
        {
            ShowToast("没有待摆放设备");
            return;
        }

        var dialog = new BatchPlaceDialog(_viewModel.UnplacedDevices.ToList(), _viewModel.RackNodes.ToList())
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true
            && _viewModel.BatchPlaceUnplaced(dialog.SelectedDevices, dialog.SelectedRackId) > 0)
        {
            ShowToast(_viewModel.StatusText);
        }
    }

    private void BatchLink_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BatchLinkDialog(_viewModel) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Plan is not { } plan)
            return;

        var result = _viewModel.ApplyBatchLinks(plan);
        if (result.Created > 0)
            ShowToast(_viewModel.StatusText);
    }

    // ── 待摆放面板拖出摆放 ──────────────────────────────────────────

    private UnplacedDeviceEntry? _pendingPlace;

    private void UnplacedItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.IsLinkMode)
            return; // 连线模式下不做摆放（避免交互混淆）
        if (sender is not Border { DataContext: UnplacedDeviceEntry entry })
            return;

        if (e.ClickCount == 2)
        {
            _viewModel.PlaceUnplaced(entry.Sn, entry.DeviceType); // 双击 = 自动落点（无障碍备选）
            e.Handled = true;
            return;
        }

        _pendingPlace = entry;
        Mouse.Capture(EditCanvas);
        e.Handled = true;
    }

    // ── 橡皮筋接线（Node-RED 式：连线模式内按住锚点拖出预览线）──────────

    private void Anchor_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.IsLinkMode)
            return; // 非连线模式：锚点不参与（正常节点拖拽）
        if (sender is not Ellipse { DataContext: DesignerNodeViewModel node } ellipse)
            return;

        var anchorIndex = (ellipse.Tag as string) switch
        {
            "Left" => 0,
            "Right" => 1,
            "Top" => 2,
            _ => 3
        };
        var anchor = DesignerLinkViewModel.AnchorsOf(node)[anchorIndex];
        _viewModel.BeginWire(node, anchor.X, anchor.Y);
        Mouse.Capture(EditCanvas); // 捕获后续移动/抬起（即使鼠标移出节点）
        e.Handled = true; // 阻止冒泡到 Thumb（避免误触发节点拖拽/点选）
    }

    private void EditCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_spacePan || _viewModel.IsLinkMode)
            return; // 平移/连线模式不框选
        if (e.OriginalSource is Polyline)
            return; // 线上 = 选中连线（其事件已处理选择）

        var p = e.GetPosition(EditCanvas);
        _viewModel.BeginMarquee(p.X, p.Y); // 空白处按下 = 框选（节点上由 Thumb 吞事件不到这里）
        Mouse.Capture(EditCanvas);
        e.Handled = true;
    }

    private void EditCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_panStart is { } panOrigin)
        {
            var current = e.GetPosition(CanvasScroll);
            CanvasScroll.ScrollToHorizontalOffset(_panOffsetX + (panOrigin.X - current.X));
            CanvasScroll.ScrollToVerticalOffset(_panOffsetY + (panOrigin.Y - current.Y));
            return;
        }

        var p = e.GetPosition(EditCanvas);
        if (_viewModel.IsMarqueeActive)
        {
            _viewModel.UpdateMarquee(p.X, p.Y);
            return;
        }
        if (_pendingPlace is not null)
        {
            _viewModel.PreviewDropTarget(p.X, p.Y); // 待摆放拖出：悬停机柜高亮预览
            return;
        }
        if (!_viewModel.IsWireDragging)
            return;
        _viewModel.UpdateWire(p.X, p.Y);
    }

    // ── 缩放（滚轮）/ 平移（空格拖拽）──────────────────────────────

    private bool _spacePan;
    private Point? _panStart;
    private double _panOffsetX;
    private double _panOffsetY;

    private void EditCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var p = e.GetPosition(EditCanvas); // 以鼠标位置为缩放中心（Draw.io/Figma 手感）
        _viewModel.ZoomAt(e.Delta > 0 ? 1.15 : 1 / 1.15, p.X, p.Y);
        e.Handled = true;
    }

    private void EditCanvas_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_spacePan)
            return;
        _panStart = e.GetPosition(CanvasScroll);
        _panOffsetX = CanvasScroll.HorizontalOffset;
        _panOffsetY = CanvasScroll.VerticalOffset;
        Mouse.Capture(EditCanvas);
        e.Handled = true; // 空格平移优先于节点拖拽/锚点接线
    }

    private void EditCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_panStart is not null)
        {
            _panStart = null;
            Mouse.Capture(null);
            return;
        }

        var p = e.GetPosition(EditCanvas);
        if (_viewModel.IsMarqueeActive)
        {
            _viewModel.EndMarquee(p.X, p.Y);
            Mouse.Capture(null);
            return;
        }
        if (_pendingPlace is not null)
        {
            _viewModel.PlaceUnplaced(_pendingPlace.Sn, _pendingPlace.DeviceType, p.X, p.Y);
            _pendingPlace = null;
            Mouse.Capture(null);
            return;
        }
        if (!_viewModel.IsWireDragging)
            return;
        _viewModel.EndWire(p.X, p.Y, canceled: false);
        Mouse.Capture(null);
    }

    private void ValidationFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        var tag = (ValidationFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _viewModel.ValidationIssueFilter = Enum.TryParse<DesignerValidationIssueFilter>(tag, out var filter)
            ? filter
            : DesignerValidationIssueFilter.All;
    }

    private void ValidationIssueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ValidationIssueList.SelectedItem is not DesignerValidationIssue issue)
            return;
        var target = _viewModel.LocateValidationIssue(issue);
        if (target.Node is not null)
            FindThumbOf(target.Node)?.BringIntoView();
        if (target.Link is not null)
        {
            FindVisualDescendants<Polyline>(this)
                .FirstOrDefault(p => ReferenceEquals(p.DataContext, target.Link))?
                .BringIntoView();
        }
        if (target.Node is null && target.Link is null && !string.IsNullOrWhiteSpace(issue.DeviceSn))
        {
            FindVisualDescendants<Border>(this)
                .FirstOrDefault(b => b.DataContext is UnplacedDeviceEntry entry
                    && string.Equals(entry.Sn, issue.DeviceSn, StringComparison.OrdinalIgnoreCase))?
                .BringIntoView();
        }
    }

    // ── 保存反馈：成功 = 轻量 toast（自动消失），失败 = 模态弹框给原因 ──

    private DispatcherTimer? _toastTimer;

    private void OnSaveFeedback(string message, SaveFeedbackKind kind)
    {
        if (SelfTestMode)
            return;
        if (kind == SaveFeedbackKind.Success)
        {
            ShowToast(message);
            return;
        }

        var title = kind == SaveFeedbackKind.ValidationError ? "保存被阻止" : "保存失败";
        var icon = kind == SaveFeedbackKind.ValidationError ? MessageBoxImage.Warning : MessageBoxImage.Error;
        MessageBox.Show(this, message, title, MessageBoxButton.OK, icon);
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };
        _toastTimer.Start();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (SelfTestMode)
            return;

        if (_viewModel.IsDirty)
        {
            var result = MessageBox.Show(
                "布局有未保存的修改，确定退出？", "未保存的修改",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                e.Cancel = true;
        }
    }

    // ── 自测模式（--selftest）：合成路由事件验证拖拽全链路，无需真实鼠标 ──
    // 背景：自动化环境的桌面可能锁定（LockApp 前台），SendInput 不可达窗口；
    // DragStarted/DragDelta 是可编程触发的路由事件，等效验证 XAML 事件接线 + VM 拖拽逻辑。

    public int RunSelfTest()
    {
        var failures = new List<string>();
        App.Log($"SELFTEST state: nodes={_viewModel.Nodes.Count} free={_viewModel.FreeNodes.Count} racks={_viewModel.RackNodes.Count} filePath={_viewModel.TopologyFilePath} status='{_viewModel.StatusText}'");

        // 演示配置首个设备 = rack-r1 的单成员（dev-sim-pd-001, 36,56），正好覆盖拖出/拖入/跨机柜全路径。
        // 断言用精确目标位（10px 网格倍数 + 框中心），避免依赖画布布局的脆弱容差。
        var device = _viewModel.FreeNodes.FirstOrDefault(n => n.Kind == TopologyNodeKind.Device)
            ?? throw new InvalidOperationException("selftest: no device node");
        var deviceThumb = FindThumbOf(device)
            ?? throw new InvalidOperationException("selftest: device thumb not found in visual tree");

        var startContainerId = device.ContainerId;
        var startRack = _viewModel.RackNodes.FirstOrDefault(r => string.Equals(r.Id, startContainerId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("selftest: owning rack not found");

        void DragDeviceTo(double targetX, double targetY)
        {
            deviceThumb.RaiseEvent(new DragStartedEventArgs(0, 0));
            deviceThumb.RaiseEvent(new DragDeltaEventArgs(Snap10(targetX) - device.X, Snap10(targetY) - device.Y));
            deviceThumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        }

        // 1) 拖出机柜（核心 bug 回归：修复前机柜框跟着设备拉伸，成员永远出不来）
        var maxFrameBottom = _viewModel.RackNodes.Max(r => r.FrameY + r.FrameH);
        DragDeviceTo(device.X, maxFrameBottom + 200);
        if (!string.IsNullOrEmpty(device.ContainerId))
            failures.Add($"escape: containerId='{device.ContainerId}' after dragging beyond all rack frames");
        App.Log($"SELFTEST escape: containerId='{device.ContainerId}' at ({device.X},{device.Y})");

        // 2) 拖入机柜：中心落在机柜框中心 → 归属
        DragDeviceTo(startRack.FrameX + startRack.FrameW / 2 - device.Width / 2,
                     startRack.FrameY + startRack.FrameH / 2 - device.Height / 2);
        if (!string.Equals(device.ContainerId, startRack.Id, StringComparison.OrdinalIgnoreCase))
            failures.Add($"join: containerId='{device.ContainerId}' expected '{startRack.Id}'");
        App.Log($"SELFTEST join: containerId='{device.ContainerId}'");

        // 3) 机柜框自适应：DragCompleted 后框应把设备包进 Frame 几何
        var rack = _viewModel.RackNodes.FirstOrDefault(r => string.Equals(r.Id, device.ContainerId, StringComparison.OrdinalIgnoreCase));
        if (rack is null)
        {
            failures.Add("rack frame: owning rack not found");
        }
        else
        {
            var inside = device.X >= rack.FrameX && device.Y >= rack.FrameY
                && device.X + device.Width <= rack.FrameX + rack.FrameW
                && device.Y + device.Height <= rack.FrameY + rack.FrameH;
            if (!inside)
                failures.Add($"rack frame: device not inside frame (frame=({rack.FrameX},{rack.FrameY},{rack.FrameW},{rack.FrameH}) device=({device.X},{device.Y},{device.Width},{device.Height}))");
            App.Log($"SELFTEST rack-frame: frame=({rack.FrameX},{rack.FrameY},{rack.FrameW},{rack.FrameH}) contains={inside}");
        }

        // 4) 组移动：拖机柜 → 子项跟随
        if (rack is not null)
        {
            var rackThumb = FindThumbOf(rack);
            if (rackThumb is null)
                failures.Add("rack thumb not found in visual tree");
            else
            {
                var childBeforeX = device.X;
                rackThumb.RaiseEvent(new DragStartedEventArgs(0, 0));
                rackThumb.RaiseEvent(new DragDeltaEventArgs(50, 0));
                rackThumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
                if (Math.Abs(device.X - (childBeforeX + 50)) > 1)
                    failures.Add($"group drag: child ({childBeforeX}) → ({device.X}), expected +50");
                App.Log($"SELFTEST group-drag: child {childBeforeX} → {device.X}");
            }
        }

        // 5) 跨机柜迁移：拖到另一机柜框中心 → 归属切换
        var targetRack = _viewModel.RackNodes.FirstOrDefault(r => !string.Equals(r.Id, device.ContainerId, StringComparison.OrdinalIgnoreCase));
        if (targetRack is null)
        {
            failures.Add("cross-rack: no other rack available");
        }
        else
        {
            DragDeviceTo(targetRack.FrameX + targetRack.FrameW / 2 - device.Width / 2,
                         targetRack.FrameY + targetRack.FrameH / 2 - device.Height / 2);
            if (!string.Equals(device.ContainerId, targetRack.Id, StringComparison.OrdinalIgnoreCase))
                failures.Add($"cross-rack: containerId='{device.ContainerId}' expected '{targetRack.Id}'");
            App.Log($"SELFTEST cross-rack: containerId='{device.ContainerId}' target='{targetRack.Id}'");

            // 5b) 机柜内拖拽调序 + 自动校准：拖到另一成员下方 → 落座后顺序交换（Y 序）且左对齐
            var other = _viewModel.Nodes.FirstOrDefault(n => n.Kind == TopologyNodeKind.Device
                && n != device
                && string.Equals(n.ContainerId, device.ContainerId, StringComparison.OrdinalIgnoreCase));
            if (other is null)
            {
                failures.Add("reorder: no other member in target rack");
            }
            else
            {
                DragDeviceTo(device.X, other.Y + 10); // 拖到其下方（中心仍在框内 → 不释放）
                if (device.Y <= other.Y)
                    failures.Add($"reorder: device.Y={device.Y} should be below other.Y={other.Y} (slot order swap)");
                if (Math.Abs(device.X - other.X) > 1)
                    failures.Add($"calibrate: device.X={device.X} != other.X={other.X} (members should be left-aligned)");
                App.Log($"SELFTEST reorder+calibrate: device=({device.X},{device.Y}) other=({other.X},{other.Y})");
            }
        }

        // 6) 设备类型：内置三类型 + 自定义类型，SN 候选按类型过滤
        _viewModel.AddDeviceCommand.Execute("Pd");
        _viewModel.AddDeviceCommand.Execute("Wm");
        _viewModel.AddDeviceCommand.Execute("Wba");
        _viewModel.AddDeviceCommand.Execute("Otdr");

        var newDevices = _viewModel.Nodes.Where(n => n.Kind == TopologyNodeKind.Device).TakeLast(4).ToList();
        var expectedTypes = new[] { "Pd", "Wm", "Wba", "Otdr" };
        if (newDevices.Count < 4)
        {
            failures.Add($"device-type: expected 4 new devices, got {newDevices.Count}");
        }
        else
        {
            for (var i = 0; i < 4; i++)
            {
                if (!string.Equals(newDevices[i].DeviceType, expectedTypes[i], StringComparison.OrdinalIgnoreCase))
                    failures.Add($"device-type[{i}]: '{newDevices[i].DeviceType}' expected '{expectedTypes[i]}'");
            }

            // WM 的 SN 候选 = 系统级单台身份
            if (newDevices[1].SnCandidates.Count != 1 || !string.Equals(newDevices[1].SnCandidates[0], "WM", StringComparison.OrdinalIgnoreCase))
                failures.Add($"wm-sn-candidates: [{string.Join(",", newDevices[1].SnCandidates)}] expected [WM]");

            // 自定义类型回到元件面板
            if (!_viewModel.DeviceTypeEntries.Any(d => string.Equals(d.Key, "Otdr", StringComparison.OrdinalIgnoreCase)))
                failures.Add("palette: custom type 'Otdr' missing from DeviceTypeEntries");

            // 落点断言：新增设备不与任何机柜框/图元相交（不再落入机柜）
            foreach (var added in newDevices)
            {
                var overlaps = _viewModel.Nodes.Any(other => other != added && RectsOverlap(added, other));
                if (overlaps)
                    failures.Add($"spawn: '{added.DeviceType}' at ({added.X},{added.Y}) overlaps existing content");
            }
        }
        App.Log($"SELFTEST device-types: {string.Join(", ", newDevices.Select(n => $"{n.DeviceType}:{n.DeviceSn}"))}");

        // 7) 类型持久化：ExportSettings → JSON 写盘 → 重读（临时文件，不动真实配置）
        var tempPath = Path.Combine(Path.GetTempPath(), $"designer-selftest-{Guid.NewGuid():N}.json");
        try
        {
            TopologyJson.Save(tempPath, _viewModel.ExportSettings());
            var reloaded = TopologyJson.Load(tempPath);
            var reloadedTypes = reloaded.Nodes
                .Where(n => n.Kind == TopologyNodeKind.Device)
                .Select(n => n.DeviceType)
                .ToList();
            foreach (var expected in expectedTypes)
            {
                if (!reloadedTypes.Contains(expected, StringComparer.OrdinalIgnoreCase))
                    failures.Add($"device-type round-trip: '{expected}' missing after reload");
            }
            App.Log($"SELFTEST round-trip: deviceTypes=[{string.Join(",", reloadedTypes)}]");
        }
        finally
        {
            try { File.Delete(tempPath); } catch { /* ignore */ }
        }

        // 8) 连线锚点契约：端点必须精确落在两端节点的四边中点上；平行连线（同节点对）端点不重合
        foreach (var link in _viewModel.Links)
        {
            var fromHit = DesignerLinkViewModel.AnchorsOf(link.FromNode)
                .Any(a => Math.Abs(a.X - link.X1) < 0.01 && Math.Abs(a.Y - link.Y1) < 0.01);
            var toHit = DesignerLinkViewModel.AnchorsOf(link.ToNode)
                .Any(a => Math.Abs(a.X - link.X2) < 0.01 && Math.Abs(a.Y - link.Y2) < 0.01);
            if (!fromHit || !toHit)
                failures.Add($"anchors: link '{link.ToolTipText}' endpoint not on edge midpoint (from={fromHit} to={toHit})");
        }
        var parallelGroups = _viewModel.Links
            .GroupBy(l => (l.FromNode, l.ToNode))
            .Where(g => g.Count() > 1);
        foreach (var group in parallelGroups)
        {
            var distinctEndpoints = group.Select(l => (l.X1, l.Y1, l.X2, l.Y2)).Distinct().Count();
            if (distinctEndpoints != group.Count())
                failures.Add($"anchors: {group.Count()} parallel links share endpoints (expected distinct anchor pairs)");
        }
        App.Log($"SELFTEST anchors: {_viewModel.Links.Count} links all on edge midpoints, parallel groups={parallelGroups.Count()}");

        // 9) Undo/Redo（Memento 快照）：空拖不入栈 / 添加撤销重做 / 多级撤销 / 拖拽撤销
        string Snap() => JsonSerializer.Serialize(_viewModel.ExportSettings(), TopologyJson.Options);

        // 9a) 空拖（无位移）不产生撤销步
        var depth0 = _viewModel.UndoDepth;
        _viewModel.BeginDrag(device);
        _viewModel.EndDrag();
        if (_viewModel.UndoDepth != depth0)
            failures.Add($"undo: no-move drag pushed entry (depth {_viewModel.UndoDepth} != {depth0})");

        // 9b) 添加工位 → 撤销回到添加前（JSON 全等）→ 重做恢复
        var beforeAdd = Snap();
        _viewModel.AddNodeCommand.Execute("Station");
        var afterAdd = Snap();
        if (beforeAdd == afterAdd)
            failures.Add("undo-prep: add station did not change state");
        if (_viewModel.UndoDepth != depth0 + 1)
            failures.Add($"undo: depth after add = {_viewModel.UndoDepth}, expected {depth0 + 1}");
        _viewModel.UndoCommand.Execute(null);
        var afterUndo = Snap();
        if (afterUndo != beforeAdd)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "debug-beforeAdd.json"), beforeAdd);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "debug-afterUndo.json"), afterUndo);
            failures.Add("undo: state != pre-add snapshot");
        }
        _viewModel.RedoCommand.Execute(null);
        var afterRedo = Snap();
        if (afterRedo != afterAdd)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "debug-afterAdd.json"), afterAdd);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "debug-afterRedo.json"), afterRedo);
            failures.Add("redo: state != post-add snapshot");
        }

        // 9c) 多级撤销：连退两步 → 撤销工位添加 + Otdr 设备添加
        _viewModel.UndoCommand.Execute(null); // 回到 beforeAdd
        _viewModel.UndoCommand.Execute(null); // 回到 Otdr 添加前
        if (_viewModel.Nodes.Any(n => n.DeviceType == "Otdr"))
            failures.Add("undo multi-level: Otdr still present after two undos");

        // 9d) 拖拽撤销（BeginDrag 延迟快照路径；VM API 直接调用，不依赖视觉树重建）
        var currentDevice = _viewModel.Nodes.First(n => n.Kind == TopologyNodeKind.Device && n.DeviceSn == device.DeviceSn);
        var beforeDrag = Snap();
        _viewModel.BeginDrag(currentDevice);
        _viewModel.Drag(currentDevice, 40, 40);
        _viewModel.EndDrag();
        _viewModel.UndoCommand.Execute(null);
        if (Snap() != beforeDrag)
            failures.Add("undo drag: state != pre-drag snapshot");
        App.Log("SELFTEST undo-redo: no-move/add/multi-level/drag all verified");

        // 10) 智能参考线：非网格参考线吸附（证明参考线 > 网格）+ 出阈值清除 + EndDrag 清空
        // rack-r2 框右缘 = 776（非 10 网格值）：原始左缘 773 → 网格只会给 770，参考线必须吸附到 776
        var refRack = _viewModel.RackNodes.First(r => string.Equals(r.Id, "rack-r2", StringComparison.OrdinalIgnoreCase));
        var refRight = refRack.FrameX + refRack.FrameW;
        var freeStation = _viewModel.Nodes.First(n => n.Kind == TopologyNodeKind.Station);

        _viewModel.BeginDrag(freeStation);
        _viewModel.Drag(freeStation, refRight - 3 - freeStation.X, 0);
        if (Math.Abs(freeStation.X - refRight) > 0.01)
            failures.Add($"smart-guide: X={freeStation.X}, expected snap to ref line {refRight} (grid would give {Math.Round((refRight - 3) / 10.0) * 10})");
        if (_viewModel.GuideX != refRight)
            failures.Add($"smart-guide: GuideX={_viewModel.GuideX}, expected {refRight}");

        // Y 参考线：成员卡底缘（按共享几何动态计算）→ 原始顶缘与底缘重合应精确吸附
        var refMember = _viewModel.Nodes.First(n => n.Kind == TopologyNodeKind.Device
            && string.Equals(n.ContainerId, "rack-r2", StringComparison.OrdinalIgnoreCase));
        var refBottom = refMember.Y + refMember.Height;
        _viewModel.Drag(freeStation, 0, refBottom - freeStation.Y);
        if (Math.Abs(freeStation.Y - refBottom) > 0.01)
            failures.Add($"smart-guide: Y={freeStation.Y}, expected snap to {refBottom}");
        if (_viewModel.GuideY != refBottom)
            failures.Add($"smart-guide: GuideY={_viewModel.GuideY}, expected {refBottom}");

        // 移出阈值（负向到稀疏区）→ 参考线消失、回退网格吸附
        _viewModel.Drag(freeStation, -200, 0);
        if (_viewModel.GuideX is not null)
            failures.Add($"smart-guide: GuideX should clear out of threshold (still {_viewModel.GuideX})");
        if (Math.Abs(freeStation.X - Snap10(freeStation.X)) > 0.01)
            failures.Add("smart-guide: fallback to grid snap failed");

        _viewModel.EndDrag();
        if (_viewModel.GuideX is not null || _viewModel.GuideY is not null)
            failures.Add("smart-guide: guides not cleared on EndDrag");
        App.Log("SELFTEST smart-guides: snap-to-ref/out-of-range/end-drag all verified");

        // 11) 橡皮筋接线：非设备源直接成线 / 设备源落点后选通道成线 / 取消 / 拖入机柜高亮
        _viewModel.IsLinkMode = true;

        // 11a) 非设备源（station-a12 → station-a13，此前不存在）：拖出即建成
        var stationA = _viewModel.Nodes.First(n => n.Id == "station-a12");
        var stationB = _viewModel.Nodes.First(n => n.Id == "station-a13");
        var linksBefore = _viewModel.Links.Count;
        _viewModel.BeginWire(stationA, stationA.X + stationA.Width, stationA.Y + stationA.Height / 2);
        _viewModel.UpdateWire(stationB.X + 5, stationB.Y + 5);
        if (!stationB.IsLinkTarget)
            failures.Add("wire: target not highlighted during drag");
        _viewModel.EndWire(stationB.X + 5, stationB.Y + 5, canceled: false);
        if (_viewModel.Links.Count != linksBefore + 1)
            failures.Add($"wire: non-device link not created (links {_viewModel.Links.Count} != {linksBefore + 1})");
        if (_viewModel.IsWireDragging)
            failures.Add("wire: still dragging after EndWire");
        if (stationB.IsLinkTarget)
            failures.Add("wire: target highlight not cleared");

        // 11b) 设备源（SIM-PD-001 → split-1）：落点出通道面板，选 CH3 成线
        var pdDevice = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-001");
        var splitter = _viewModel.Nodes.First(n => n.Id == "split-1");
        _viewModel.BeginWire(pdDevice, pdDevice.X + pdDevice.Width, pdDevice.Y + pdDevice.Height / 2);
        _viewModel.EndWire(splitter.X + 5, splitter.Y + 5, canceled: false);
        if (!_viewModel.IsChooseChannelVisible)
            failures.Add("wire: channel picker not shown after device-source drop");
        _viewModel.ChooseLinkChannelCommand.Execute("CH3");
        if (!_viewModel.Links.Any(l => l.FromNode == pdDevice && l.ToNode == splitter && l.FromChannelIndex == 2))
            failures.Add("wire: device-source CH3 link not created");

        // 11c) 取消（ESC = ClearLinkState）：不成线、状态复位
        var linksBeforeCancel = _viewModel.Links.Count;
        _viewModel.BeginWire(stationA, stationA.X, stationA.Y);
        _viewModel.ClearLinkState();
        if (_viewModel.IsWireDragging)
            failures.Add("wire: cancel did not reset IsWireDragging");
        if (_viewModel.Links.Count != linksBeforeCancel)
            failures.Add("wire: cancel created a link");
        _viewModel.IsLinkMode = false;

        // 11d) 拖入机柜高亮（IsDropTarget 死代码接活）+ 松手清除
        var rackForHighlight = _viewModel.RackNodes.First();
        _viewModel.BeginDrag(pdDevice);
        _viewModel.Drag(pdDevice,
            rackForHighlight.FrameX + rackForHighlight.FrameW / 2 - pdDevice.X - pdDevice.Width / 2,
            rackForHighlight.FrameY + rackForHighlight.FrameH / 2 - pdDevice.Y - pdDevice.Height / 2);
        if (!rackForHighlight.IsDropTarget)
            failures.Add("drop-target: rack not highlighted while dragging over it");
        _viewModel.EndDrag();
        if (rackForHighlight.IsDropTarget)
            failures.Add("drop-target: highlight not cleared after EndDrag");
        App.Log("SELFTEST wire: non-device/device-channel/cancel/drop-target all verified");

        // 12) 卡高与共享几何引擎一致 + 连线穿透 Z 序（机柜框 < 连线 < 设备卡）
        foreach (var node in _viewModel.Nodes.Where(n => n.Kind != TopologyNodeKind.Rack))
        {
            var expectedHeight = TopologyLayoutEngine.NodeHeight((TopologyLayoutNodeKind)(int)node.Kind, node.ChannelCount);
            if (Math.Abs(node.Height - expectedHeight) > 0.01)
                failures.Add($"card-height: node '{node.Id}' ({node.Kind}) Height={node.Height}, expected {expectedHeight} (shared layout engine)");
        }
        // Z 序：连线 ItemsControl 必须位于机柜框层之后、设备层之前（穿透机柜框直达设备）
        var canvasChildren = EditCanvas.Children.Cast<DependencyObject>().ToList();
        var rackLayerIndex = canvasChildren.FindIndex(c => c is ItemsControl ic && ReferenceEquals(ic.ItemsSource, _viewModel.RackNodes));
        var freeLayerIndex = canvasChildren.FindIndex(c => c is ItemsControl ic && ReferenceEquals(ic.ItemsSource, _viewModel.FreeNodes));
        var linkLayers = canvasChildren.Select((c, i) => (c, i))
            .Where(t => t.c is ItemsControl ic && ReferenceEquals(ic.ItemsSource, _viewModel.Links))
            .Select(t => t.i).ToList();
        if (rackLayerIndex < 0 || freeLayerIndex < 0 || linkLayers.Count != 2)
            failures.Add($"z-order: layers not found (rack={rackLayerIndex} free={freeLayerIndex} links={linkLayers.Count})");
        else if (linkLayers.Any(i => i < rackLayerIndex || i > freeLayerIndex))
            failures.Add($"z-order: link layers must be between rack ({rackLayerIndex}) and free ({freeLayerIndex}), got [{string.Join(",", linkLayers)}]");
        App.Log($"SELFTEST card-height+zorder: shared layout engine, layers rack={rackLayerIndex} links=[{string.Join(",", linkLayers)}] free={freeLayerIndex}");

        // 13) 待摆放设备面板：清单=启用的采集域−已摆放（WBA-003/004/005 在 appsettings 中为 Enabled=false，不入清单）
        // 初始：4 台启用设备全部已摆放 → 清单空（✓ 全部已摆放）
        if (_viewModel.UnplacedDevices.Count != 0)
            failures.Add($"unplaced: expected 0 initially (all enabled devices placed), got {_viewModel.UnplacedDevices.Count}");

        // 13a) 删除启用设备 WBA-002 → 回池（清单=[WBA-002]）
        var wbaNode = _viewModel.Nodes.First(n => n.DeviceSn == "WBA-002");
        _viewModel.SelectedNode = wbaNode;
        _viewModel.DeleteSelectionCommand.Execute(null);
        if (_viewModel.UnplacedDevices.Count != 1 || _viewModel.UnplacedDevices[0].Sn != "WBA-002")
            failures.Add($"unplaced: expected [WBA-002] after delete, got [{string.Join(",", _viewModel.UnplacedDevices.Select(u => u.Sn))}]");

        // 13b) 摆放到 rack-r1 框中心 → 归属 rack-r1，清单清空
        var targetRack13 = _viewModel.RackNodes.First(r => r.Id == "rack-r1");
        _viewModel.PlaceUnplaced("WBA-002", "Wba",
            targetRack13.FrameX + targetRack13.FrameW / 2,
            targetRack13.FrameY + targetRack13.FrameH / 2);
        var placed = _viewModel.Nodes.FirstOrDefault(n => n.DeviceSn == "WBA-002");
        if (placed is null)
            failures.Add("unplaced: WBA-002 not placed");
        else if (!string.Equals(placed.ContainerId, "rack-r1", StringComparison.OrdinalIgnoreCase))
            failures.Add($"unplaced: WBA-002 containerId='{placed.ContainerId}' expected 'rack-r1'");
        if (_viewModel.UnplacedDevices.Count != 0)
            failures.Add($"unplaced: expected 0 after placing WBA-002, got {_viewModel.UnplacedDevices.Count}");

        // 13c) 重复摆放同一 SN → 拒绝（节点数不变）
        var nodesBeforeDup = _viewModel.Nodes.Count;
        _viewModel.PlaceUnplaced("WBA-002", "Wba", 900, 500);
        if (_viewModel.Nodes.Count != nodesBeforeDup)
            failures.Add("unplaced: duplicate SN placement was not rejected");
        App.Log("SELFTEST unplaced: empty-initial/delete-return/place-clear/dup-guard all verified");

        // 14) 键盘/右键标配：方向键微调（合并事务）/ 成员调序 / Ctrl+D 复制
        // 14a) 自由节点微调：X 按网格步长移动；同节点连续微调合并为一步撤销
        var freeNode14 = _viewModel.Nodes.First(n => n.Id == "station-a13");
        var depthBefore14 = _viewModel.UndoDepth;
        var xBefore14 = freeNode14.X;
        _viewModel.NudgeNode(freeNode14, 10, 0);
        if (freeNode14.X != xBefore14 + 10)
            failures.Add($"nudge: X={freeNode14.X}, expected {xBefore14 + 10}");
        _viewModel.NudgeNode(freeNode14, 10, 0);
        if (_viewModel.UndoDepth != depthBefore14 + 1)
            failures.Add($"nudge: repeated nudges should coalesce into one undo step (depth {_viewModel.UndoDepth} != {depthBefore14 + 1})");

        // 14b) 成员设备大步长调序：rack-r1 内 SIM-PD-001 下移越过 WBA-002 → 落座后顺序交换
        var memberPd = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-001");
        var memberWba = _viewModel.Nodes.First(n => n.DeviceSn == "WBA-002");
        _viewModel.NudgeNode(memberPd, 0, memberWba.Y - memberPd.Y + 10);
        if (memberPd.Y <= memberWba.Y)
            failures.Add($"nudge-member: device.Y={memberPd.Y} should be below other.Y={memberWba.Y} (slot reorder)");
        if (Math.Abs(memberPd.X - memberWba.X) > 1)
            failures.Add("nudge-member: members should stay left-aligned after settle");

        // 14c) 复制工位：+1 节点、Label 带"副本"、X 偏移 +20、一步撤销删除副本
        var countBeforeDup = _viewModel.Nodes.Count;
        _viewModel.DuplicateNode(freeNode14);
        var dup = _viewModel.Nodes.Last();
        if (dup.Label != freeNode14.Label + " 副本")
            failures.Add($"duplicate: Label='{dup.Label}' expected '{freeNode14.Label} 副本'");
        if (dup.X != freeNode14.X + 20)
            failures.Add($"duplicate: X={dup.X}, expected {freeNode14.X + 20}");
        if (dup.Id == freeNode14.Id)
            failures.Add("duplicate: new node reused source Id");
        _viewModel.UndoCommand.Execute(null);
        if (_viewModel.Nodes.Count != countBeforeDup)
            failures.Add("duplicate: undo did not remove the copy");

        // 14d) 复制设备：SN 清空（防重复占位校验错误）
        _viewModel.DuplicateNode(memberPd);
        if (_viewModel.Nodes.Last().DeviceSn != "")
            failures.Add("duplicate: device copy should clear SN (prevent duplicate occupancy)");
        App.Log("SELFTEST nudge+duplicate: coalesce/reorder/offset+undo/clear-sn all verified");

        // 15) 正交折线：端点仍为锚点 + 全段水平或垂直 + 相邻无重复点
        foreach (var link in _viewModel.Links)
        {
            var pts = link.RoutePoints;
            if (pts.Count < 2)
            {
                failures.Add($"orthogonal: link '{link.ToolTipText}' has {pts.Count} points");
                continue;
            }
            if (Math.Abs(pts[0].X - link.X1) > 0.01 || Math.Abs(pts[0].Y - link.Y1) > 0.01)
                failures.Add($"orthogonal: route start != from-anchor for '{link.ToolTipText}'");
            if (Math.Abs(pts[^1].X - link.X2) > 0.01 || Math.Abs(pts[^1].Y - link.Y2) > 0.01)
                failures.Add($"orthogonal: route end != to-anchor for '{link.ToolTipText}'");
            for (var i = 1; i < pts.Count; i++)
            {
                var dx = Math.Abs(pts[i].X - pts[i - 1].X);
                var dy = Math.Abs(pts[i].Y - pts[i - 1].Y);
                if (dx > 0.01 && dy > 0.01)
                    failures.Add($"orthogonal: link '{link.ToolTipText}' has diagonal segment {pts[i - 1]}→{pts[i]}");
                if (dx < 0.01 && dy < 0.01)
                    failures.Add($"orthogonal: link '{link.ToolTipText}' has duplicate consecutive points");
            }
        }
        App.Log($"SELFTEST orthogonal: {_viewModel.Links.Count} links anchor-endpoint + h/v-only segments + no-dups");

        // 16) 校验显示：短文本紧凑（不被工具栏遮挡）+ 全文留在 Summary 供 tooltip
        if (!_viewModel.HasValidationErrors)
            failures.Add("validation: expected errors from empty-SN devices");
        if (!_viewModel.ValidationShortText.StartsWith("✗"))
            failures.Add($"validation: short text '{_viewModel.ValidationShortText}' should start with ✗ on errors");
        if (_viewModel.ValidationShortText.Length > 12)
            failures.Add($"validation: short text too long for toolbar ('{_viewModel.ValidationShortText}')");
        if (!_viewModel.ValidationSummary.Contains("DeviceSn") && !_viewModel.ValidationSummary.Contains("empty"))
            failures.Add("validation: full summary should keep detail for tooltip");
        App.Log($"SELFTEST validation-display: short='{_viewModel.ValidationShortText}' full-len={_viewModel.ValidationSummary.Length}");

        // 17) 缩放：ZoomAt 中心记录 + 上下限夹紧（0.25x–4x）
        _viewModel.ZoomAt(2.0, 100, 80);
        if (Math.Abs(_viewModel.Zoom - 2.0) > 0.001)
            failures.Add($"zoom: Zoom={_viewModel.Zoom}, expected 2.0");
        if (_viewModel.ZoomCenterX != 100 || _viewModel.ZoomCenterY != 80)
            failures.Add($"zoom: center=({_viewModel.ZoomCenterX},{_viewModel.ZoomCenterY}), expected (100,80)");
        _viewModel.ZoomAt(0.01, 0, 0);
        if (Math.Abs(_viewModel.Zoom - 0.25) > 0.001)
            failures.Add($"zoom: min clamp failed (Zoom={_viewModel.Zoom})");
        _viewModel.ZoomAt(100, 0, 0);
        if (Math.Abs(_viewModel.Zoom - 4.0) > 0.001)
            failures.Add($"zoom: max clamp failed (Zoom={_viewModel.Zoom})");
        _viewModel.ZoomAt(0.25, 0, 0); // 回到 1.0
        if (Math.Abs(_viewModel.Zoom - 1.0) > 0.001)
            failures.Add($"zoom: restore to 1.0 failed (Zoom={_viewModel.Zoom})");
        App.Log("SELFTEST zoom: center/min-clamp/max-clamp/restore all verified");

        // 18) 多选/框选/对齐/分布/组操作
        // 18a) 框选：两个自由节点位置构造选区 → 命中 2 个
        var msA = _viewModel.Nodes.First(n => n.Id == "station-a12");
        var msB = _viewModel.Nodes.First(n => n.Id == "split-1");
        var msMinX = Math.Min(msA.X, msB.X) - 5;
        var msMinY = Math.Min(msA.Y, msB.Y) - 5;
        var msMaxX = Math.Max(msA.X + msA.Width, msB.X + msB.Width) + 5;
        var msMaxY = Math.Max(msA.Y + msA.Height, msB.Y + msB.Height) + 5;
        _viewModel.BeginMarquee(msMinX, msMinY);
        _viewModel.UpdateMarquee(msMaxX, msMaxY);
        _viewModel.EndMarquee(msMaxX, msMaxY);
        if (_viewModel.SelectedNodes.Count != 2 || !_viewModel.SelectedNodes.Contains(msA) || !_viewModel.SelectedNodes.Contains(msB))
            failures.Add($"marquee: expected [station-a12, split-1], got [{string.Join(",", _viewModel.SelectedNodes.Select(n => n.Id))}]");
        if (!_viewModel.CanAlignSelection)
            failures.Add("marquee: CanAlignSelection should be true for 2 selections");

        // 18b) 左对齐收敛 minX + 撤销恢复各自原值（撤销重建 VM，重新解析引用）
        var a0 = msA.X;
        var b0 = msB.X;
        var expectMinX = Math.Min(a0, b0);
        _viewModel.AlignLeftCommand.Execute(null);
        if (msA.X != expectMinX || msB.X != expectMinX)
            failures.Add($"align-left: X not converged to {expectMinX} (a={msA.X} b={msB.X})");
        _viewModel.UndoCommand.Execute(null);
        var msA2 = _viewModel.Nodes.First(n => n.Id == "station-a12");
        var msB2 = _viewModel.Nodes.First(n => n.Id == "split-1");
        if (msA2.X != a0 || msB2.X != b0)
            failures.Add("align-left: undo did not restore positions");

        // 18c) 组移动：多选后拖 leader，其余按相同增量（相对位置保持）
        _viewModel.SetSelection(new[] { msA2, msB2 });
        var ax = msA2.X;
        var bx = msB2.X;
        var ay = msA2.Y;
        var by = msB2.Y;
        _viewModel.BeginDrag(msA2);
        _viewModel.Drag(msA2, 40, 20);
        _viewModel.EndDrag();
        var actualDx = msA2.X - ax;
        var actualDy = msA2.Y - ay;
        if (Math.Abs(msB2.X - bx - actualDx) > 0.01 || Math.Abs(msB2.Y - by - actualDy) > 0.01)
            failures.Add($"group-move: follower moved ({msB2.X - bx},{msB2.Y - by}), leader moved ({actualDx},{actualDy})");

        // 18d) 横向等距分布（3 个自由节点）：相邻 gap 一致（±网格容差）
        var d1 = msA2;
        var d2 = msB2;
        var d3 = _viewModel.Nodes.First(n => n.Id == "station-a13");
        _viewModel.SetSelection(new[] { d1, d2, d3 });
        _viewModel.DistributeHorizontalCommand.Execute(null);
        var sorted = new[] { d1, d2, d3 }.OrderBy(n => n.X).ToList();
        var gap1 = sorted[1].X - (sorted[0].X + sorted[0].Width);
        var gap2 = sorted[2].X - (sorted[1].X + sorted[1].Width);
        if (Math.Abs(gap1 - gap2) > 10)
            failures.Add($"distribute-h: gaps unequal ({gap1} vs {gap2})");

        // 18e) 组删除：多选两个节点一并删除，撤销整体恢复
        _viewModel.SetSelection(new[] { d1, d3 });
        var countBeforeDel = _viewModel.Nodes.Count;
        _viewModel.DeleteSelectionCommand.Execute(null);
        if (_viewModel.Nodes.Count != countBeforeDel - 2)
            failures.Add($"group-delete: expected -2 nodes, got {countBeforeDel - _viewModel.Nodes.Count}");
        _viewModel.UndoCommand.Execute(null);
        if (_viewModel.Nodes.Count != countBeforeDel)
            failures.Add("group-delete: undo did not restore both nodes");
        App.Log("SELFTEST multi: marquee/align-left+undo/group-move/distribute/group-delete all verified");

        // 19) 底图：设置/持久化 round-trip（v2 附加字段，主程序忽略）+ 清除
        _viewModel.SetBackground("floorplan-demo.png");
        var exportedBg = _viewModel.ExportSettings();
        if (exportedBg.BackgroundImage != "floorplan-demo.png")
            failures.Add($"background: stored '{exportedBg.BackgroundImage}'");
        if (exportedBg.BackgroundOpacity <= 0)
            failures.Add("background: opacity should be > 0");
        var tempBgPath = Path.Combine(Path.GetTempPath(), $"designer-bg-{Guid.NewGuid():N}.json");
        try
        {
            TopologyJson.Save(tempBgPath, exportedBg);
            var reloadedBg = TopologyJson.Load(tempBgPath);
            if (reloadedBg.BackgroundImage != "floorplan-demo.png" || reloadedBg.BackgroundOpacity <= 0)
                failures.Add("background: round-trip lost fields");
        }
        finally { try { File.Delete(tempBgPath); } catch { } }
        _viewModel.ClearBackground();
        if (_viewModel.ExportSettings().BackgroundImage != "")
            failures.Add("background: ClearBackground did not clear stored path");
        App.Log("SELFTEST background: set/round-trip/clear verified");

        // 20) 保存反馈事件：成功 = Success / 校验失败 = ValidationError（写临时文件，不碰真配置）
        var feedbackLog = new List<(string Msg, SaveFeedbackKind Kind)>();
        _viewModel.SaveFeedback += (msg, kind) => feedbackLog.Add((msg, kind));

        var saveTempPath = Path.Combine(Path.GetTempPath(), $"designer-save-{Guid.NewGuid():N}.json");
        _viewModel.TopologyFilePath = saveTempPath;
        // 先补全所有空 SN（此前步骤产生的空 SN 设备）使校验通过，才能测到 Success 反馈；SN 必须唯一（否则变重复占位）
        var snSeq = 0;
        foreach (var n in _viewModel.Nodes.Where(n => n.Kind == TopologyNodeKind.Device && string.IsNullOrWhiteSpace(n.DeviceSn)))
            n.DeviceSn = $"X-VALID-{++snSeq}";
        _viewModel.SaveCommand.Execute(null);
        if (!feedbackLog.Any(f => f.Kind == SaveFeedbackKind.Success))
            failures.Add("save-feedback: no Success feedback after valid save");
        if (!File.Exists(saveTempPath))
            failures.Add("save-feedback: temp save file not written");
        try { File.Delete(saveTempPath); } catch { }

        // 制造校验失败（空 SN 设备）→ 反馈必须为 ValidationError
        _viewModel.AddDeviceCommand.Execute("Otdr"); // 自定义类型无候选 → SN 为空 → 校验错误
        _viewModel.SaveCommand.Execute(null);
        if (!feedbackLog.Any(f => f.Kind == SaveFeedbackKind.ValidationError))
            failures.Add("save-feedback: no ValidationError feedback after invalid save");
        App.Log($"SELFTEST save-feedback: {feedbackLog.Count} events, kinds=[{string.Join(",", feedbackLog.Select(f => f.Kind).Distinct())}]");

        _viewModel.AddNodeCommand.Execute("Station");
        var batchTargetAId = _viewModel.Nodes.Last().Id;
        _viewModel.AddNodeCommand.Execute("Station");
        var batchTargetBId = _viewModel.Nodes.Last().Id;
        var batchPdId = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-001").Id;
        var batchSplitterId = _viewModel.Nodes.First(n => n.Id == "split-1").Id;
        DesignerNodeViewModel BatchNode(string id) => _viewModel.Nodes.First(n => n.Id == id);

        var batchLinkDepth = _viewModel.UndoDepth;
        var batchLinkCount = _viewModel.Links.Count;
        var fanInPlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.ChannelsToSingleTarget,
            BatchNode(batchPdId),
            new[] { 5, 6 },
            new[] { BatchNode(batchTargetAId) });
        if (!fanInPlan.CanApply || fanInPlan.CreateCount != 2)
            failures.Add($"batch-fan-in: invalid plan ({fanInPlan.Summary})");
        var fanInResult = _viewModel.ApplyBatchLinks(fanInPlan);
        if (fanInResult.Created != 2 || _viewModel.Links.Count != batchLinkCount + 2)
            failures.Add($"batch-fan-in: expected 2 new links, created={fanInResult.Created} count={_viewModel.Links.Count}");
        if (_viewModel.UndoDepth != batchLinkDepth + 1)
            failures.Add($"batch-fan-in: expected one undo step, depth {_viewModel.UndoDepth} != {batchLinkDepth + 1}");
        _viewModel.UndoCommand.Execute(null);
        if (_viewModel.Links.Count != batchLinkCount)
            failures.Add("batch-fan-in: one undo did not remove the whole batch");
        _viewModel.RedoCommand.Execute(null);
        if (_viewModel.Links.Count != batchLinkCount + 2)
            failures.Add("batch-fan-in: redo did not restore the whole batch");
        _viewModel.UndoCommand.Execute(null);

        var orderedPlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.ChannelsToOrderedTargets,
            BatchNode(batchPdId),
            new[] { 5, 6 },
            new[] { BatchNode(batchTargetAId), BatchNode(batchTargetBId) });
        var orderedResult = _viewModel.ApplyBatchLinks(orderedPlan);
        if (orderedResult.Created != 2
            || !_viewModel.Links.Any(l => l.FromNode.Id == batchPdId && l.FromChannelIndex == 5 && l.ToNode.Id == batchTargetAId)
            || !_viewModel.Links.Any(l => l.FromNode.Id == batchPdId && l.FromChannelIndex == 6 && l.ToNode.Id == batchTargetBId))
        {
            failures.Add("batch-ordered: one-to-one channel mapping is incorrect");
        }

        var duplicatePlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.ChannelsToOrderedTargets,
            BatchNode(batchPdId),
            new[] { 5, 6 },
            new[] { BatchNode(batchTargetAId), BatchNode(batchTargetBId) });
        var duplicateDepth = _viewModel.UndoDepth;
        var duplicateResult = _viewModel.ApplyBatchLinks(duplicatePlan);
        if (duplicatePlan.DuplicateCount != 2 || duplicateResult.Created != 0 || _viewModel.UndoDepth != duplicateDepth)
            failures.Add("batch-duplicate: duplicates were not skipped without an undo step");

        var conflictPlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.ChannelsToSingleTarget,
            BatchNode(batchPdId),
            new[] { 5 },
            new[] { BatchNode(batchSplitterId) });
        var conflictCount = _viewModel.Links.Count;
        var conflictResult = _viewModel.ApplyBatchLinks(conflictPlan);
        if (conflictPlan.ConflictCount != 1 || conflictPlan.CanApply || conflictResult.Created != 0
            || _viewModel.Links.Count != conflictCount)
        {
            failures.Add("batch-conflict: an existing channel connection did not block the batch");
        }
        _viewModel.UndoCommand.Execute(null);

        var fanOutPlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.NodeToMultipleTargets,
            BatchNode(batchSplitterId),
            Array.Empty<int>(),
            new[] { BatchNode(batchTargetAId), BatchNode(batchTargetBId) });
        var fanOutDepth = _viewModel.UndoDepth;
        var fanOutCount = _viewModel.Links.Count;
        var fanOutResult = _viewModel.ApplyBatchLinks(fanOutPlan);
        if (fanOutResult.Created != 2 || _viewModel.Links.Count != fanOutCount + 2
            || _viewModel.UndoDepth != fanOutDepth + 1)
        {
            failures.Add("batch-fan-out: expected two links and one undo step");
        }
        _viewModel.UndoCommand.Execute(null);
        if (_viewModel.Links.Count != fanOutCount)
            failures.Add("batch-fan-out: one undo did not restore the previous links");

        var invalidChannelPlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.ChannelsToSingleTarget,
            BatchNode(batchPdId),
            new[] { BatchNode(batchPdId).ChannelCount },
            new[] { BatchNode(batchTargetAId) });
        var mismatchPlan = _viewModel.PreviewBatchLinks(
            BatchLinkMode.ChannelsToOrderedTargets,
            BatchNode(batchPdId),
            new[] { 5, 6 },
            new[] { BatchNode(batchTargetAId) });
        if (invalidChannelPlan.Errors.Count == 0 || mismatchPlan.Errors.Count == 0)
            failures.Add("batch-validation: invalid channel or source/target count mismatch was not reported");
        App.Log("SELFTEST batch-link: fan-in/ordered/duplicates/conflict/fan-out/validation/batch-undo verified");

        var batchWbas = _viewModel.Nodes
            .Where(n => n.DeviceSn is "WBA-001" or "WBA-002")
            .ToList();
        _viewModel.SetSelection(batchWbas);
        _viewModel.DeleteSelectionCommand.Execute(null);
        var pendingBatch = _viewModel.UnplacedDevices
            .Where(e => e.Sn is "WBA-001" or "WBA-002")
            .ToList();
        if (pendingBatch.Count != 2)
            failures.Add($"batch-place-prep: expected 2 pending WBA devices, got {pendingBatch.Count}");
        var batchPlaceDepth = _viewModel.UndoDepth;
        var batchPlaceNodeCount = _viewModel.Nodes.Count;
        var beforeBatchPlace = Snap();
        var batchPlaced = _viewModel.BatchPlaceUnplaced(pendingBatch, "rack-r2");
        if (batchPlaced != 2 || _viewModel.Nodes.Count != batchPlaceNodeCount + 2)
            failures.Add($"batch-place: expected 2 placed devices, result={batchPlaced} nodes={_viewModel.Nodes.Count}");
        if (_viewModel.UndoDepth != batchPlaceDepth + 1)
            failures.Add($"batch-place: expected one undo step, depth {_viewModel.UndoDepth} != {batchPlaceDepth + 1}");
        if (_viewModel.Nodes.Where(n => n.DeviceSn is "WBA-001" or "WBA-002")
            .Any(n => !string.Equals(n.ContainerId, "rack-r2", StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("batch-place: not all devices were assigned to rack-r2");
        }
        _viewModel.UndoCommand.Execute(null);
        if (Snap() != beforeBatchPlace)
            failures.Add("batch-place: one undo did not restore the pre-batch snapshot");
        _viewModel.RedoCommand.Execute(null);
        if (_viewModel.Nodes.Where(n => n.DeviceSn is "WBA-001" or "WBA-002")
            .Any(n => !string.Equals(n.ContainerId, "rack-r2", StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("batch-place: redo did not restore both rack assignments");
        }
        App.Log("SELFTEST batch-place: two-device placement/rack-assignment/undo/redo verified");

        void VerifyBatchCreate(
            TopologyNodeKind kind,
            string prefix,
            int start,
            int count,
            int ports,
            BatchCreateLayout layout)
        {
            var before = Snap();
            var beforeCount = _viewModel.Nodes.Count;
            var beforeDepth = _viewModel.UndoDepth;
            var existing = _viewModel.Nodes.ToList();
            var created = _viewModel.BatchCreateNodes(kind, prefix, start, count, ports, layout);
            var added = _viewModel.Nodes.Skip(beforeCount).ToList();
            if (created != count || added.Count != count)
            {
                failures.Add($"batch-create-{kind}: expected {count}, created={created} added={added.Count}");
                return;
            }
            if (_viewModel.UndoDepth != beforeDepth + 1)
                failures.Add($"batch-create-{kind}: expected one undo step");
            if (added.Select(n => n.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != count)
                failures.Add($"batch-create-{kind}: generated duplicate node ids");
            for (var i = 0; i < count; i++)
            {
                var expectedLabel = DesignerViewModel.BatchCreateLabel(kind, prefix, start + i);
                if (added[i].Label != expectedLabel)
                    failures.Add($"batch-create-{kind}: label '{added[i].Label}' expected '{expectedLabel}'");
                if (existing.Any(old => RectsOverlap(old, added[i])))
                    failures.Add($"batch-create-{kind}: '{added[i].Label}' overlaps existing content");
                if (kind == TopologyNodeKind.Splitter && added[i].PortCount != ports)
                    failures.Add($"batch-create-splitter: expected {ports} ports, got {added[i].PortCount}");
                for (var j = i + 1; j < count; j++)
                {
                    if (RectsOverlap(added[i], added[j]))
                        failures.Add($"batch-create-{kind}: '{added[i].Label}' overlaps '{added[j].Label}'");
                }
            }

            if (layout == BatchCreateLayout.Horizontal && added.Select(n => n.Y).Distinct().Count() != 1)
                failures.Add($"batch-create-{kind}: horizontal batch has different Y positions");
            if (layout == BatchCreateLayout.Vertical && added.Select(n => n.X).Distinct().Count() != 1)
                failures.Add($"batch-create-{kind}: vertical batch has different X positions");
            if (layout == BatchCreateLayout.Grid && kind == TopologyNodeKind.Station)
            {
                if (added.Take(4).Select(n => n.Y).Distinct().Count() != 1
                    || added.Take(4).Select(n => n.X).Distinct().Count() != 4)
                {
                    failures.Add("batch-create-station: expected a four-column grid for 16 stations");
                }
            }

            _viewModel.UndoCommand.Execute(null);
            if (Snap() != before)
                failures.Add($"batch-create-{kind}: undo did not restore the pre-create snapshot");
            _viewModel.RedoCommand.Execute(null);
            if (_viewModel.Nodes.Count != beforeCount + count)
                failures.Add($"batch-create-{kind}: redo did not restore the whole batch");
            _viewModel.UndoCommand.Execute(null);
        }

        VerifyBatchCreate(TopologyNodeKind.Rack, "机柜 T", 1, 2, 0, BatchCreateLayout.Horizontal);
        VerifyBatchCreate(TopologyNodeKind.Splitter, "分光器 T", 3, 3, 12, BatchCreateLayout.Vertical);
        VerifyBatchCreate(TopologyNodeKind.Station, "工位 A", 1, 16, 0, BatchCreateLayout.Grid);

        var invalidCreateCount = _viewModel.Nodes.Count;
        var invalidCreateDepth = _viewModel.UndoDepth;
        var invalidCreateResult = _viewModel.BatchCreateNodes(
            TopologyNodeKind.Station, "工位 X", 1, 201, 0, BatchCreateLayout.Grid);
        if (invalidCreateResult != 0 || _viewModel.Nodes.Count != invalidCreateCount
            || _viewModel.UndoDepth != invalidCreateDepth)
        {
            failures.Add("batch-create-validation: invalid count changed state or undo history");
        }
        App.Log("SELFTEST batch-create: rack-horizontal/splitter-vertical/station-grid/no-overlap/labels/ports/undo-redo/validation verified");

        var channelRange = ChannelRangeParser.Parse("1-8,12,16-20", 50);
        if (!channelRange.IsValid || channelRange.Channels.Count != 14
            || ChannelRangeParser.Format(channelRange.Channels) != "1-8,12,16-20")
        {
            failures.Add($"channel-range: parse/format mismatch ({channelRange.Error}, count={channelRange.Channels.Count})");
        }
        var chineseRange = ChannelRangeParser.Parse("1，2；3-4", 4);
        if (!chineseRange.IsValid || ChannelRangeParser.Format(chineseRange.Channels) != "1-4")
            failures.Add("channel-range: Chinese separators or consecutive compression failed");
        var duplicateRange = ChannelRangeParser.Parse("1,1,2-3", 3);
        if (!duplicateRange.IsValid || ChannelRangeParser.Format(duplicateRange.Channels) != "1-3")
            failures.Add("channel-range: duplicate channels were not normalized");
        var invalidRange = ChannelRangeParser.Parse("1-8,x,12", 50);
        if (invalidRange.IsValid || invalidRange.ErrorPosition != 5)
            failures.Add($"channel-range: invalid token position expected 5, got {invalidRange.ErrorPosition}");
        var reversedRange = ChannelRangeParser.Parse("8-2", 8);
        if (reversedRange.IsValid || reversedRange.ErrorPosition != 2)
            failures.Add($"channel-range: reversed range position expected 2, got {reversedRange.ErrorPosition}");
        var overflowRange = ChannelRangeParser.Parse("49-51", 50);
        if (overflowRange.IsValid || overflowRange.Error?.Contains("CH51") != true)
            failures.Add("channel-range: out-of-range channel was not identified");
        var emptyTokenRange = ChannelRangeParser.Parse("1,,2", 2);
        if (emptyTokenRange.IsValid || emptyTokenRange.ErrorPosition != 3)
            failures.Add($"channel-range: empty token position expected 3, got {emptyTokenRange.ErrorPosition}");
        if (!ChannelRangeParser.Parse("", 0).IsValid)
            failures.Add("channel-range: empty expression should be valid with zero channels");

        var queryPd = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-001");
        var queryStation = _viewModel.Nodes.First(n => n.Id == "station-a12");
        if (!BatchNodeQuery.Matches(queryPd, "sim-pd 001")
            || BatchNodeQuery.Matches(queryPd, "A12")
            || !BatchNodeQuery.Matches(queryStation, "工位 a12"))
        {
            failures.Add("batch-query: SN/Label/Id multi-term filtering is incorrect");
        }
        var queryNodes = _viewModel.Nodes.Take(8).ToList();
        var nameOrdered = BatchNodeQuery.OrderTargets(queryNodes, BatchTargetSortMode.Name);
        var expectedNameOrdered = queryNodes.OrderBy(n => n.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToList();
        if (!nameOrdered.SequenceEqual(expectedNameOrdered))
            failures.Add("batch-query: name ordering is incorrect");
        var canvasOrdered = BatchNodeQuery.OrderTargets(queryNodes, BatchTargetSortMode.Canvas);
        var expectedCanvasOrdered = queryNodes.OrderBy(n => n.Y).ThenBy(n => n.X)
            .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToList();
        if (!canvasOrdered.SequenceEqual(expectedCanvasOrdered))
            failures.Add("batch-query: canvas ordering is incorrect");
        if (!BatchNodeQuery.OrderTargets(queryNodes, BatchTargetSortMode.Manual).SequenceEqual(queryNodes))
            failures.Add("batch-query: manual ordering did not preserve the current sequence");
        App.Log("SELFTEST batch-query: channel expressions/errors/formatting/search/name-canvas-manual-order verified");

        var emptySnNode = _viewModel.Nodes.First(n => n.Kind == TopologyNodeKind.Device
            && string.IsNullOrWhiteSpace(n.DeviceSn));
        if (!_viewModel.ValidationIssues.Any(i => i.Severity == DesignerIssueSeverity.Error
            && i.NodeId == emptySnNode.Id && i.Message.Contains("DeviceSn")))
        {
            failures.Add("validation-center: structural error lost its node metadata");
        }
        if (!_viewModel.ValidationIssues.Any(i => i.Message.Contains("CH") && i.Message.Contains("未接入")))
            failures.Add("validation-center: missing PD channel coverage warning");
        if (_viewModel.ValidationIssues.Any(i => i.DeviceSn?.StartsWith("WBA") == true
            && i.Message.Contains("没有任何光路连接")))
        {
            failures.Add("validation-center: WBA was incorrectly treated as an optical PD source");
        }

        _viewModel.AddNodeCommand.Execute("Splitter");
        var domainSplitter = _viewModel.Nodes.Last();
        var splitterIssues = _viewModel.ValidationIssues.Where(i => i.NodeId == domainSplitter.Id).ToList();
        if (!splitterIssues.Any(i => i.Message.Contains("没有输入"))
            || !splitterIssues.Any(i => i.Message.Contains("没有输出"))
            || splitterIssues.Any(i => i.Severity != DesignerIssueSeverity.Warning))
        {
            failures.Add("validation-center: splitter input/output warnings are incorrect");
        }
        var splitterLocation = _viewModel.LocateValidationIssue(splitterIssues.First());
        if (splitterLocation.Node != domainSplitter || _viewModel.SelectedNode != domainSplitter)
            failures.Add("validation-center: clicking a splitter issue did not select its node");
        _viewModel.UndoCommand.Execute(null);

        _viewModel.AddNodeCommand.Execute("Station");
        var domainStation = _viewModel.Nodes.Last();
        if (!_viewModel.ValidationIssues.Any(i => i.NodeId == domainStation.Id && i.Message.Contains("没有上游")))
            failures.Add("validation-center: station upstream warning missing");
        _viewModel.UndoCommand.Execute(null);

        var multiPd = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-001");
        var multiTarget = _viewModel.Nodes.First(n => n.Id == "station-a13");
        _viewModel.IsLinkMode = true;
        _viewModel.NodeClickCommand.Execute(multiPd);
        _viewModel.ChooseLinkChannelCommand.Execute("CH3");
        _viewModel.NodeClickCommand.Execute(multiTarget);
        _viewModel.IsLinkMode = false;
        if (!_viewModel.ValidationIssues.Any(i => i.DeviceSn == "SIM-PD-001"
            && i.Message.Contains("CH3") && i.Message.Contains("不同下游")))
        {
            failures.Add("validation-center: multiple downstream warning missing for CH3");
        }
        _viewModel.UndoCommand.Execute(null);

        var cycleSource = _viewModel.Nodes.First(n => n.Id == "station-a13");
        var cycleTarget = _viewModel.Nodes.First(n => n.Id == "split-1");
        _viewModel.IsLinkMode = true;
        _viewModel.NodeClickCommand.Execute(cycleSource);
        _viewModel.NodeClickCommand.Execute(cycleTarget);
        _viewModel.IsLinkMode = false;
        var cycleIssue = _viewModel.ValidationIssues.FirstOrDefault(i => i.Message.Contains("循环"));
        if (cycleIssue is null || cycleIssue.Severity != DesignerIssueSeverity.Warning || cycleIssue.LinkIndex is null)
        {
            failures.Add("validation-center: non-self cycle was not reported as a warning with link metadata");
        }
        else
        {
            var cycleLocation = _viewModel.LocateValidationIssue(cycleIssue);
            if (cycleLocation.Link is null || cycleLocation.Link.FromNode != cycleSource
                || cycleLocation.Link.ToNode != cycleTarget || _viewModel.SelectedLink != cycleLocation.Link)
            {
                failures.Add("validation-center: clicking a cycle issue did not select its link");
            }
        }
        _viewModel.UndoCommand.Execute(null);

        _viewModel.ValidationIssueFilter = DesignerValidationIssueFilter.Errors;
        if (_viewModel.FilteredValidationIssues.Any(i => i.Severity != DesignerIssueSeverity.Error))
            failures.Add("validation-center: error filter returned warnings");
        _viewModel.ValidationIssueFilter = DesignerValidationIssueFilter.Warnings;
        if (_viewModel.FilteredValidationIssues.Any(i => i.Severity != DesignerIssueSeverity.Warning))
            failures.Add("validation-center: warning filter returned errors");
        _viewModel.ValidationIssueFilter = DesignerValidationIssueFilter.All;
        App.Log("SELFTEST validation-center: metadata/pd-coverage/splitter/station/multi-downstream/cycle/location/filter verified");

        void VerifyTemplate(BusinessTemplatePreview preview, int expectedNodes, int expectedLinks, Action? verify = null)
        {
            var before = Snap();
            var beforeNodes = _viewModel.Nodes.Count;
            var beforeLinks = _viewModel.Links.Count;
            var beforeDepth = _viewModel.UndoDepth;
            var created = _viewModel.ApplyBusinessTemplate(preview);
            if (!preview.CanApply || created != expectedNodes
                || _viewModel.Nodes.Count != beforeNodes + expectedNodes
                || _viewModel.Links.Count != beforeLinks + expectedLinks
                || _viewModel.UndoDepth != beforeDepth + 1)
            {
                failures.Add($"template-{preview.Request.Kind}: apply/count/undo mismatch (created={created}, nodes={_viewModel.Nodes.Count}, links={_viewModel.Links.Count})");
                return;
            }
            verify?.Invoke();
            _viewModel.UndoCommand.Execute(null);
            if (Snap() != before)
                failures.Add($"template-{preview.Request.Kind}: one undo did not restore the pre-template snapshot");
            _viewModel.RedoCommand.Execute(null);
            if (_viewModel.Nodes.Count != beforeNodes + expectedNodes || _viewModel.Links.Count != beforeLinks + expectedLinks)
                failures.Add($"template-{preview.Request.Kind}: redo did not restore the template");
            _viewModel.UndoCommand.Execute(null);
        }

        var templateWbas = _viewModel.Nodes.Where(n => n.DeviceSn is "WBA-001" or "WBA-002").ToList();
        _viewModel.SetSelection(templateWbas);
        _viewModel.DeleteSelectionCommand.Execute(null);
        var rackDevices = _viewModel.UnplacedDevices.Where(e => e.Sn is "WBA-001" or "WBA-002").ToList();
        var rackPreview = _viewModel.PreviewBusinessTemplate(new BusinessTemplateRequest
        {
            Kind = BusinessTemplateKind.StandardRack,
            RackPrefix = "机柜 T",
            RackNumber = 1,
            SelectedDevices = rackDevices
        });
        VerifyTemplate(rackPreview, 3, 0, () =>
        {
            var rack = _viewModel.Nodes.FirstOrDefault(n => n.Label == "机柜 T01");
            if (rack is null || _viewModel.Nodes.Where(n => n.DeviceSn is "WBA-001" or "WBA-002")
                .Any(n => n.ContainerId != rack.Id))
            {
                failures.Add("template-rack: devices were not placed into the generated rack");
            }
        });

        var emptyRackPreview = _viewModel.PreviewBusinessTemplate(new BusinessTemplateRequest
        {
            Kind = BusinessTemplateKind.StandardRack,
            RackPrefix = "机柜 Empty",
            RackNumber = 1
        });
        if (!emptyRackPreview.CanApply || emptyRackPreview.NewNodeCount != 1)
            failures.Add("template-rack: empty rack preview should be valid");

        var stationPreview = _viewModel.PreviewBusinessTemplate(new BusinessTemplateRequest
        {
            Kind = BusinessTemplateKind.StationGroup,
            StationPrefix = "工位 SG",
            StationStart = 1,
            StationCount = 3,
            StationLayout = BatchCreateLayout.Grid
        });
        VerifyTemplate(stationPreview, 3, 0, () =>
        {
            if (!_viewModel.Nodes.Any(n => n.Label == "工位 SG03"))
                failures.Add("template-station-group: expected 工位 SG03");
        });

        var splitSource = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-002");
        var existingSplitter = _viewModel.Nodes.First(n => n.Id == "split-1");
        var splitPreview = _viewModel.PreviewBusinessTemplate(new BusinessTemplateRequest
        {
            Kind = BusinessTemplateKind.SplitChain,
            SourceDevice = splitSource,
            ChannelExpression = "1-4",
            ExistingSplitter = existingSplitter,
            StationPrefix = "工位 SC",
            StationStart = 1,
            StationCount = 4,
            StationLayout = BatchCreateLayout.Grid
        });
        if (!splitPreview.CanApply || splitPreview.NewLinkCount != 8)
            failures.Add($"template-split: preview invalid ({splitPreview.DisplayText})");
        VerifyTemplate(splitPreview, 4, 8, () =>
        {
            if (_viewModel.Links.Count(l => l.FromNode.DeviceSn == "SIM-PD-002"
                    && l.FromChannelIndex >= 0 && l.FromChannelIndex <= 3 && l.ToNode.Id == "split-1") != 4
                || _viewModel.Links.Count(l => l.FromNode.Id == "split-1"
                    && l.ToNode.Label.StartsWith("工位 SC")) != 4)
            {
                failures.Add("template-split: input/output links are incorrect");
            }
        });

        var opticalSource = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-002");
        var opticalPreview = _viewModel.PreviewBusinessTemplate(new BusinessTemplateRequest
        {
            Kind = BusinessTemplateKind.PdOpticalPath,
            SourceDevice = opticalSource,
            ChannelExpression = "5-8",
            SplitterPrefix = "分光器 T",
            SplitterStart = 1,
            SplitterPortCount = 12,
            StationPrefix = "工位 PO",
            StationStart = 1,
            StationCount = 3,
            StationLayout = BatchCreateLayout.Vertical
        });
        VerifyTemplate(opticalPreview, 4, 7, () =>
        {
            var splitter = _viewModel.Nodes.FirstOrDefault(n => n.Label == "分光器 T01");
            if (splitter is null || splitter.PortCount != 12
                || _viewModel.Links.Count(l => l.FromNode.DeviceSn == "SIM-PD-002"
                    && l.FromChannelIndex >= 4 && l.FromChannelIndex <= 7 && l.ToNode == splitter) != 4
                || _viewModel.Links.Count(l => l.FromNode == splitter) != 3)
            {
                failures.Add("template-optical-path: new splitter or links are incorrect");
            }
        });

        var conflictSource = _viewModel.Nodes.First(n => n.DeviceSn == "SIM-PD-001");
        var conflictSplitter = _viewModel.Nodes.First(n => n.Id == "split-1");
        var conflictTemplate = _viewModel.PreviewBusinessTemplate(new BusinessTemplateRequest
        {
            Kind = BusinessTemplateKind.SplitChain,
            SourceDevice = conflictSource,
            ChannelExpression = "1",
            ExistingSplitter = conflictSplitter,
            StationCount = 2
        });
        var beforeConflict = Snap();
        var conflictDepth = _viewModel.UndoDepth;
        var conflictTemplateResult = _viewModel.ApplyBusinessTemplate(conflictTemplate);
        if (conflictTemplate.CanApply || conflictTemplateResult != 0 || Snap() != beforeConflict
            || _viewModel.UndoDepth != conflictDepth)
        {
            failures.Add("template-conflict: existing channel connection did not block without side effects");
        }
        App.Log("SELFTEST business-templates: rack/empty-rack/station-group/split-chain/optical-path/one-undo/conflict verified");

        foreach (var failure in failures)
            App.Log($"SELFTEST FAIL: {failure}");
        App.Log(failures.Count == 0
            ? "SELFTEST PASS"
            : $"SELFTEST FAILED ({failures.Count} failures)");
        return failures.Count;
    }

    private static double Snap10(double value) => Math.Round(value / 10.0) * 10;

    /// <summary>两节点的渲染矩形是否相交（机柜用 Frame 几何，其余用 X/Y/宽高）。</summary>
    private static bool RectsOverlap(DesignerNodeViewModel a, DesignerNodeViewModel b)
    {
        double ax = a.Kind == TopologyNodeKind.Rack ? a.FrameX : a.X;
        double ay = a.Kind == TopologyNodeKind.Rack ? a.FrameY : a.Y;
        double aw = a.Kind == TopologyNodeKind.Rack ? a.FrameW : a.Width;
        double ah = a.Kind == TopologyNodeKind.Rack ? a.FrameH : a.Height;
        double bx = b.Kind == TopologyNodeKind.Rack ? b.FrameX : b.X;
        double by = b.Kind == TopologyNodeKind.Rack ? b.FrameY : b.Y;
        double bw = b.Kind == TopologyNodeKind.Rack ? b.FrameW : b.Width;
        double bh = b.Kind == TopologyNodeKind.Rack ? b.FrameH : b.Height;
        return ax < bx + bw && ax + aw > bx && ay < by + bh && ay + ah > by;
    }

    private Thumb? FindThumbOf(DesignerNodeViewModel node)
    {
        var rackItems = FindVisualDescendants<ItemsControl>(this)
            .FirstOrDefault(ic => ReferenceEquals(ic.ItemsSource, _viewModel.RackNodes));
        return FindThumb(rackItems, node) ?? FindThumb(
            FindVisualDescendants<ItemsControl>(this)
                .FirstOrDefault(ic => ReferenceEquals(ic.ItemsSource, _viewModel.FreeNodes)), node);
    }

    private static Thumb? FindThumb(DependencyObject? root, DesignerNodeViewModel node)
    {
        if (root is null)
            return null;
        foreach (var thumb in FindVisualDescendants<Thumb>(root))
        {
            if (ReferenceEquals(thumb.DataContext, node))
                return thumb;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched)
                yield return matched;
            foreach (var descendant in FindVisualDescendants<T>(child))
                yield return descendant;
        }
    }
}
