using System.Windows;
using System.Windows.Controls;
using TopologyDesigner.Contract;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class BatchCreateDialog : Window
{
    public TopologyNodeKind Kind { get; private set; }
    public string NamePrefix { get; private set; } = "";
    public int StartNumber { get; private set; }
    public int Count { get; private set; }
    public int PortCount { get; private set; }
    public BatchCreateLayout Layout { get; private set; }

    public BatchCreateDialog()
    {
        InitializeComponent();
        KindCombo.SelectedIndex = 2;
        LayoutCombo.SelectedIndex = 2;
        UpdateKind();
        UpdatePreview();
    }

    private TopologyNodeKind SelectedKind => Enum.TryParse<TopologyNodeKind>(
        (KindCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var kind)
        ? kind
        : TopologyNodeKind.Station;

    private BatchCreateLayout SelectedLayout => Enum.TryParse<BatchCreateLayout>(
        (LayoutCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var layout)
        ? layout
        : BatchCreateLayout.Grid;

    private void KindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateKind();
        UpdatePreview();
    }

    private void UpdateKind()
    {
        if (PrefixText is null)
            return;
        PrefixText.Text = SelectedKind switch
        {
            TopologyNodeKind.Rack => "机柜 ",
            TopologyNodeKind.Splitter => "分光器 ",
            _ => "工位 A"
        };
        PortPanel.Visibility = SelectedKind == TopologyNodeKind.Splitter ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Input_Changed(object sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (PreviewText is null || StartText is null || CountText is null || PortCountText is null)
            return;
        var start = 0;
        var count = 0;
        var ports = 0;
        var valid = int.TryParse(StartText.Text, out start) && start >= 1
            && int.TryParse(CountText.Text, out count) && count is >= 1 and <= 200
            && int.TryParse(PortCountText.Text, out ports) && ports >= 1;
        if (!valid)
        {
            PreviewText.Text = "请输入有效参数：起始编号 ≥ 1，数量 1～200，分光器端口数 ≥ 1。";
            ApplyButton.IsEnabled = false;
            return;
        }

        var first = DesignerViewModel.BatchCreateLabel(SelectedKind, PrefixText.Text, start);
        var last = DesignerViewModel.BatchCreateLabel(SelectedKind, PrefixText.Text, start + count - 1);
        var columns = SelectedLayout switch
        {
            BatchCreateLayout.Horizontal => count,
            BatchCreateLayout.Vertical => 1,
            _ => (int)Math.Ceiling(Math.Sqrt(count))
        };
        var layoutText = SelectedLayout switch
        {
            BatchCreateLayout.Horizontal => "横向排列",
            BatchCreateLayout.Vertical => "纵向排列",
            _ => $"自动方阵（{columns} 列）"
        };
        PreviewText.Text = count == 1
            ? $"将创建 {first}；{layoutText}，整批一步撤销。"
            : $"将创建 {count} 个图元：{first} 至 {last}；{layoutText}，整批一步撤销。";
        ApplyButton.IsEnabled = true;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        UpdatePreview();
        if (!ApplyButton.IsEnabled)
            return;

        Kind = SelectedKind;
        NamePrefix = PrefixText.Text;
        StartNumber = int.Parse(StartText.Text);
        Count = int.Parse(CountText.Text);
        PortCount = int.Parse(PortCountText.Text);
        Layout = SelectedLayout;
        DialogResult = true;
    }
}
