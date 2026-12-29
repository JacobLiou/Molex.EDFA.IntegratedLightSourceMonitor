using System.Windows;
using System.Windows.Controls;
using TopologyDesigner.Contract;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class BusinessTemplateDialog : Window
{
    private readonly DesignerViewModel _viewModel;

    public BusinessTemplatePreview? Preview { get; private set; }

    public BusinessTemplateDialog(DesignerViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        UnplacedDeviceList.ItemsSource = _viewModel.UnplacedDevices.ToList();
        SourceDeviceCombo.ItemsSource = _viewModel.GetBatchSourceDevices();
        ExistingSplitterCombo.ItemsSource = _viewModel.Nodes.Where(n => n.Kind == TopologyNodeKind.Splitter).ToList();
        SourceDeviceCombo.SelectedIndex = SourceDeviceCombo.Items.Count > 0 ? 0 : -1;
        ExistingSplitterCombo.SelectedIndex = ExistingSplitterCombo.Items.Count > 0 ? 0 : -1;
        UnplacedDeviceList.SelectAll();
        TemplateKindCombo.SelectedIndex = 0;
        UpdateVisibility();
        InvalidatePreview();
    }

    private BusinessTemplateKind SelectedKind => Enum.TryParse<BusinessTemplateKind>(
        (TemplateKindCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var kind)
        ? kind
        : BusinessTemplateKind.StandardRack;

    private BatchCreateLayout SelectedLayout => Enum.TryParse<BatchCreateLayout>(
        (StationLayoutCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var layout)
        ? layout
        : BatchCreateLayout.Grid;

    private void TemplateKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateVisibility();
        InvalidatePreview();
    }

    private void UpdateVisibility()
    {
        var kind = SelectedKind;
        RackPanel.Visibility = kind == BusinessTemplateKind.StandardRack ? Visibility.Visible : Visibility.Collapsed;
        StationPanel.Visibility = kind == BusinessTemplateKind.StandardRack ? Visibility.Collapsed : Visibility.Visible;
        SourcePanel.Visibility = kind is BusinessTemplateKind.SplitChain or BusinessTemplateKind.PdOpticalPath
            ? Visibility.Visible : Visibility.Collapsed;
        ExistingSplitterPanel.Visibility = kind == BusinessTemplateKind.SplitChain ? Visibility.Visible : Visibility.Collapsed;
        NewSplitterPanel.Visibility = kind == BusinessTemplateKind.PdOpticalPath ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Input_Changed(object sender, RoutedEventArgs e) => InvalidatePreview();

    private void InvalidatePreview()
    {
        if (PreviewText is null)
            return;
        Preview = null;
        PreviewText.Text = "填写参数后先刷新预览；任何输入变化都会使旧预览失效。";
        ApplyButton.IsEnabled = false;
    }

    private void SelectDevices_Click(object sender, RoutedEventArgs e) => UnplacedDeviceList.SelectAll();

    private void ClearDevices_Click(object sender, RoutedEventArgs e) => UnplacedDeviceList.UnselectAll();

    private BusinessTemplateRequest BuildRequest() => new()
    {
        Kind = SelectedKind,
        RackPrefix = RackPrefixText.Text,
        RackNumber = ParseInt(RackNumberText.Text),
        SelectedDevices = UnplacedDeviceList.SelectedItems.Cast<UnplacedDeviceEntry>().ToList(),
        SourceDevice = SourceDeviceCombo.SelectedItem as DesignerNodeViewModel,
        ChannelExpression = ChannelExpressionText.Text,
        ExistingSplitter = ExistingSplitterCombo.SelectedItem as DesignerNodeViewModel,
        SplitterPrefix = SplitterPrefixText.Text,
        SplitterStart = ParseInt(SplitterStartText.Text),
        SplitterPortCount = ParseInt(SplitterPortCountText.Text),
        StationPrefix = StationPrefixText.Text,
        StationStart = ParseInt(StationStartText.Text),
        StationCount = ParseInt(StationCountText.Text),
        StationLayout = SelectedLayout
    };

    private static int ParseInt(string text) => int.TryParse(text, out var value) ? value : 0;

    private void Preview_Click(object sender, RoutedEventArgs e) => BuildPreview();

    private void BuildPreview()
    {
        Preview = _viewModel.PreviewBusinessTemplate(BuildRequest());
        PreviewText.Text = Preview.DisplayText;
        ApplyButton.IsEnabled = Preview.CanApply;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is null)
            BuildPreview();
        if (Preview?.CanApply == true)
            DialogResult = true;
    }
}
