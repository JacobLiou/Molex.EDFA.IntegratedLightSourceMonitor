using System.Windows;
using System.Windows.Controls;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class BatchLinkDialog : Window
{
    private readonly DesignerViewModel _viewModel;

    public BatchLinkPlan? Plan { get; private set; }

    public BatchLinkDialog(DesignerViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        SourceDeviceCombo.ItemsSource = _viewModel.GetBatchSourceDevices();
        SourceNodeCombo.ItemsSource = _viewModel.GetBatchSourceNodes();
        TargetList.ItemsSource = _viewModel.GetBatchTargetNodes();
        ModeCombo.SelectedIndex = 0;
        SourceDeviceCombo.SelectedIndex = SourceDeviceCombo.Items.Count > 0 ? 0 : -1;
        SourceNodeCombo.SelectedIndex = SourceNodeCombo.Items.Count > 0 ? 0 : -1;
        RefreshMode();
        RefreshChannels();
        InvalidatePreview();
    }

    private BatchLinkMode SelectedMode => Enum.TryParse<BatchLinkMode>(
        (ModeCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var mode)
        ? mode
        : BatchLinkMode.ChannelsToSingleTarget;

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
            _ => "按目标列表的显示顺序与所选通道一一对应，数量必须一致。"
        };
    }

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshChannels();
        InvalidatePreview();
    }

    private void RefreshChannels()
    {
        if (ChannelList is null)
            return;
        var source = SourceDeviceCombo.SelectedItem as DesignerNodeViewModel;
        ChannelList.ItemsSource = source is null
            ? Array.Empty<string>()
            : Enumerable.Range(1, source.ChannelCount).Select(i => $"CH{i}").ToList();
    }

    private void SelectChannels_Click(object sender, RoutedEventArgs e) => ChannelList.SelectAll();

    private void ClearChannels_Click(object sender, RoutedEventArgs e) => ChannelList.UnselectAll();

    private void Input_SelectionChanged(object sender, SelectionChangedEventArgs e) => InvalidatePreview();

    private void InvalidatePreview()
    {
        if (SummaryText is null)
            return;
        Plan = null;
        PreviewGrid.ItemsSource = null;
        SummaryText.Text = "选择来源、通道与目标后，先刷新预览。";
        ApplyButton.IsEnabled = false;
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => BuildPreview();

    private void BuildPreview()
    {
        var mode = SelectedMode;
        var source = mode == BatchLinkMode.NodeToMultipleTargets
            ? SourceNodeCombo.SelectedItem as DesignerNodeViewModel
            : SourceDeviceCombo.SelectedItem as DesignerNodeViewModel;
        var channels = mode == BatchLinkMode.NodeToMultipleTargets
            ? Array.Empty<int>()
            : ChannelList.SelectedItems.Cast<string>().Select(c => int.Parse(c[2..]) - 1).ToArray();
        var targets = mode == BatchLinkMode.ChannelsToSingleTarget
            ? (TargetList.SelectedItem as DesignerNodeViewModel) is { } single
                ? new[] { single }
                : Array.Empty<DesignerNodeViewModel>()
            : TargetList.SelectedItems.Cast<DesignerNodeViewModel>().ToArray();

        Plan = _viewModel.PreviewBatchLinks(mode, source, channels, targets);
        PreviewGrid.ItemsSource = Plan.Items;
        SummaryText.Text = Plan.Summary;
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
