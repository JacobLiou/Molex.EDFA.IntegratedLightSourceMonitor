using System.Windows;
using System.Windows.Controls;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class BatchPlaceDialog : Window
{
    public IReadOnlyList<UnplacedDeviceEntry> SelectedDevices { get; private set; } = Array.Empty<UnplacedDeviceEntry>();
    public string SelectedRackId { get; private set; } = "";

    public BatchPlaceDialog(
        IEnumerable<UnplacedDeviceEntry> devices,
        IEnumerable<DesignerNodeViewModel> racks)
    {
        InitializeComponent();
        DeviceList.ItemsSource = devices.ToList();
        RackCombo.ItemsSource = racks.ToList();
        DeviceList.SelectAll();
        RackCombo.SelectedIndex = RackCombo.Items.Count > 0 ? 0 : -1;
        UpdateSelectionSummary();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => DeviceList.SelectAll();

    private void ClearSelection_Click(object sender, RoutedEventArgs e) => DeviceList.UnselectAll();

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionSummary();

    private void UpdateSelectionSummary() => SelectionSummary.Text = $"已选 {DeviceList.SelectedItems.Count} 台";

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "请选择至少一台待摆放设备。", "批量入柜", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (RackCombo.SelectedItem is not DesignerNodeViewModel rack)
        {
            MessageBox.Show(this, "请选择目标机柜。", "批量入柜", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SelectedDevices = DeviceList.SelectedItems.Cast<UnplacedDeviceEntry>().ToList();
        SelectedRackId = rack.Id;
        DialogResult = true;
    }
}
