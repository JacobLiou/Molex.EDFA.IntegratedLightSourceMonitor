using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class BatchLinkDialog : Window
{
    private readonly DesignerViewModel _viewModel;
    private readonly List<DesignerNodeViewModel> _sourceDevices;
    private readonly List<DesignerNodeViewModel> _sourceNodes;
    private readonly List<DesignerNodeViewModel> _allTargets;
    private readonly ObservableCollection<DesignerNodeViewModel> _targetView = new();
    private bool _initializing = true;
    private bool _refreshingViews;
    private bool _suppressChannelExpression;
    private bool _suppressChannelSelection;

    public BatchLinkPlan? Plan { get; private set; }

    public BatchLinkDialog(DesignerViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _sourceDevices = _viewModel.GetBatchSourceDevices().ToList();
        _sourceNodes = _viewModel.GetBatchSourceNodes().ToList();
        _allTargets = _viewModel.GetBatchTargetNodes().ToList();
        TargetList.ItemsSource = _targetView;
        ModeCombo.SelectedIndex = 0;
        TargetSortCombo.SelectedIndex = 0;
        RefreshSourceViews();
        RefreshMode();
        ApplyTargetSort();
        _initializing = false;
        RefreshChannels();
        InvalidatePreview();
    }

    private BatchLinkMode SelectedMode => Enum.TryParse<BatchLinkMode>(
        (ModeCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var mode)
        ? mode
        : BatchLinkMode.ChannelsToSingleTarget;

    private BatchTargetSortMode SelectedTargetSortMode => Enum.TryParse<BatchTargetSortMode>(
        (TargetSortCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var mode)
        ? mode
        : BatchTargetSortMode.Name;

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshMode();
        InvalidatePreview();
    }

    private void RefreshMode()
    {
        if (SourceDeviceCombo is null || TargetList is null)
            return;
        var nodeMode = SelectedMode == BatchLinkMode.NodeToMultipleTargets;
        SourceDeviceCombo.Visibility = nodeMode ? Visibility.Collapsed : Visibility.Visible;
        SourceNodeCombo.Visibility = nodeMode ? Visibility.Visible : Visibility.Collapsed;
        ChannelPanel.Visibility = nodeMode ? Visibility.Collapsed : Visibility.Visible;
        TargetList.SelectionMode = SelectedMode == BatchLinkMode.ChannelsToSingleTarget
            ? SelectionMode.Single
            : SelectionMode.Multiple;
        TargetHint.Text = SelectedMode switch
        {
            BatchLinkMode.ChannelsToSingleTarget => "选择一个目标，全部所选通道连接到该目标。",
            BatchLinkMode.NodeToMultipleTargets => "可选择多个目标，来源按节点连线，不涉及通道。",
            _ => "目标列表的当前显示顺序就是一对一映射顺序；可排序、搜索或手动上移/下移。"
        };
        RefreshSourceViews();
    }

    private void SourceSearch_Changed(object sender, TextChangedEventArgs e) => RefreshSourceViews();

    private void RefreshSourceViews()
    {
        if (SourceDeviceCombo is null || _sourceDevices is null)
            return;
        _refreshingViews = true;
        var previousDevice = SourceDeviceCombo.SelectedItem;
        var previousNode = SourceNodeCombo.SelectedItem;
        var search = SourceSearchText.Text;
        SourceDeviceCombo.ItemsSource = _sourceDevices.Where(n => BatchNodeQuery.Matches(n, search)).ToList();
        SourceNodeCombo.ItemsSource = _sourceNodes.Where(n => BatchNodeQuery.Matches(n, search)).ToList();
        RestoreSourceSelection(SourceDeviceCombo, previousDevice);
        RestoreSourceSelection(SourceNodeCombo, previousNode);
        _refreshingViews = false;
        var previousActive = SelectedMode == BatchLinkMode.NodeToMultipleTargets ? previousNode : previousDevice;
        var currentActive = SelectedMode == BatchLinkMode.NodeToMultipleTargets
            ? SourceNodeCombo.SelectedItem
            : SourceDeviceCombo.SelectedItem;
        if (!ReferenceEquals(previousActive, currentActive) || ChannelList.ItemsSource is null)
            RefreshChannels();
        InvalidatePreview();
    }

    private static void RestoreSourceSelection(ComboBox combo, object? previous)
    {
        combo.SelectedItem = previous is not null && combo.Items.Contains(previous) ? previous : null;
        if (combo.SelectedItem is null && combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingViews)
            return;
        RefreshChannels();
        InvalidatePreview();
    }

    private void RefreshChannels()
    {
        if (ChannelList is null)
            return;
        _suppressChannelSelection = true;
        _suppressChannelExpression = true;
        var source = SourceDeviceCombo.SelectedItem as DesignerNodeViewModel;
        ChannelList.ItemsSource = source is null
            ? Array.Empty<string>()
            : Enumerable.Range(1, source.ChannelCount).Select(i => $"CH{i}").ToList();
        ChannelList.UnselectAll();
        ChannelExpressionText.Text = "";
        ChannelErrorText.Text = "";
        _suppressChannelExpression = false;
        _suppressChannelSelection = false;
        UpdateSelectionSummary();
    }

    private void ChannelExpression_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressChannelExpression || _initializing)
            return;
        var source = SourceDeviceCombo.SelectedItem as DesignerNodeViewModel;
        var result = ChannelRangeParser.Parse(ChannelExpressionText.Text, source?.ChannelCount ?? 0);
        if (!result.IsValid)
        {
            ChannelErrorText.Text = result.Error;
            InvalidatePreview();
            return;
        }

        ChannelErrorText.Text = "";
        var selected = result.Channels.ToHashSet();
        _suppressChannelSelection = true;
        ChannelList.UnselectAll();
        foreach (var item in ChannelList.Items.Cast<string>())
        {
            if (selected.Contains(int.Parse(item[2..])))
                ChannelList.SelectedItems.Add(item);
        }
        _suppressChannelSelection = false;
        InvalidatePreview();
    }

    private void ChannelList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressChannelSelection || _initializing)
            return;
        var channels = ChannelList.SelectedItems.Cast<string>().Select(c => int.Parse(c[2..]));
        _suppressChannelExpression = true;
        ChannelExpressionText.Text = ChannelRangeParser.Format(channels);
        _suppressChannelExpression = false;
        ChannelErrorText.Text = "";
        InvalidatePreview();
    }

    private void SelectChannels_Click(object sender, RoutedEventArgs e) => ChannelList.SelectAll();

    private void ClearChannels_Click(object sender, RoutedEventArgs e) => ChannelList.UnselectAll();

    private void TargetSearch_Changed(object sender, TextChangedEventArgs e) => RefreshTargetView();

    private void TargetSort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing)
            ApplyTargetSort();
    }

    private void ApplyTargetSort()
    {
        if (SelectedTargetSortMode != BatchTargetSortMode.Manual)
        {
            var ordered = BatchNodeQuery.OrderTargets(_allTargets, SelectedTargetSortMode).ToList();
            _allTargets.Clear();
            _allTargets.AddRange(ordered);
        }
        RefreshTargetView();
    }

    private void RefreshTargetView()
    {
        if (TargetList is null)
            return;
        _refreshingViews = true;
        var selected = TargetList.SelectedItems.Cast<DesignerNodeViewModel>().ToList();
        _targetView.Clear();
        foreach (var node in _allTargets.Where(n => BatchNodeQuery.Matches(n, TargetSearchText.Text)))
            _targetView.Add(node);
        if (TargetList.SelectionMode == SelectionMode.Single)
        {
            TargetList.SelectedItem = selected.FirstOrDefault(_targetView.Contains);
        }
        else
        {
            foreach (var node in selected.Where(_targetView.Contains))
                TargetList.SelectedItems.Add(node);
        }
        _refreshingViews = false;
        UpdateMoveButtons();
        InvalidatePreview();
    }

    private void TargetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingViews)
            return;
        UpdateMoveButtons();
        InvalidatePreview();
    }

    private void MoveTargetUp_Click(object sender, RoutedEventArgs e) => MoveSelectedTarget(-1);

    private void MoveTargetDown_Click(object sender, RoutedEventArgs e) => MoveSelectedTarget(1);

    private void MoveSelectedTarget(int direction)
    {
        if (!string.IsNullOrWhiteSpace(TargetSearchText.Text)
            || TargetList.SelectedItem is not DesignerNodeViewModel selected)
        {
            return;
        }
        var index = _allTargets.IndexOf(selected);
        var targetIndex = index + direction;
        if (index < 0 || targetIndex < 0 || targetIndex >= _allTargets.Count)
            return;
        (_allTargets[index], _allTargets[targetIndex]) = (_allTargets[targetIndex], _allTargets[index]);
        TargetSortCombo.SelectedItem = TargetSortCombo.Items.Cast<ComboBoxItem>()
            .First(i => Equals(i.Tag, "Manual"));
        RefreshTargetView();
        TargetList.SelectedItem = selected;
        InvalidatePreview();
    }

    private void UpdateMoveButtons()
    {
        if (MoveTargetUpButton is null)
            return;
        var enabled = TargetList.SelectedItem is not null && string.IsNullOrWhiteSpace(TargetSearchText.Text);
        MoveTargetUpButton.IsEnabled = enabled;
        MoveTargetDownButton.IsEnabled = enabled;
    }

    private IReadOnlyList<DesignerNodeViewModel> SelectedTargets()
    {
        if (SelectedMode == BatchLinkMode.ChannelsToSingleTarget)
        {
            return TargetList.SelectedItem is DesignerNodeViewModel single
                ? new[] { single }
                : Array.Empty<DesignerNodeViewModel>();
        }
        var selected = TargetList.SelectedItems.Cast<DesignerNodeViewModel>().ToHashSet();
        return _targetView.Where(selected.Contains).ToArray();
    }

    private void InvalidatePreview()
    {
        if (SummaryText is null)
            return;
        Plan = null;
        PreviewGrid.ItemsSource = null;
        SummaryText.Text = "选择来源、通道与目标后，先刷新预览；任何输入变化都会使旧预览失效。";
        ApplyButton.IsEnabled = false;
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        if (SelectionSummaryText is null || ChannelList is null || TargetList is null)
            return;
        var sourceText = SelectedMode == BatchLinkMode.NodeToMultipleTargets
            ? "节点源"
            : $"{ChannelList.SelectedItems.Count} 通道";
        SelectionSummaryText.Text = $"已选 {sourceText} · {TargetList.SelectedItems.Count} 目标";
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => BuildPreview();

    private void BuildPreview()
    {
        if (SelectedMode != BatchLinkMode.NodeToMultipleTargets && ChannelErrorText.Text.Length > 0)
        {
            Plan = null;
            PreviewGrid.ItemsSource = null;
            SummaryText.Text = ChannelErrorText.Text;
            ApplyButton.IsEnabled = false;
            return;
        }

        var mode = SelectedMode;
        var source = mode == BatchLinkMode.NodeToMultipleTargets
            ? SourceNodeCombo.SelectedItem as DesignerNodeViewModel
            : SourceDeviceCombo.SelectedItem as DesignerNodeViewModel;
        var channels = mode == BatchLinkMode.NodeToMultipleTargets
            ? Array.Empty<int>()
            : ChannelList.SelectedItems.Cast<string>().Select(c => int.Parse(c[2..]) - 1).ToArray();
        Plan = _viewModel.PreviewBatchLinks(mode, source, channels, SelectedTargets());
        PreviewGrid.ItemsSource = Plan.Items;
        SummaryText.Text = $"{SelectionSummaryText.Text}；{Plan.Summary}";
        ApplyButton.IsEnabled = Plan.CanApply;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Plan is null)
            BuildPreview();
        if (Plan?.CanApply == true)
            DialogResult = true;
    }
}
