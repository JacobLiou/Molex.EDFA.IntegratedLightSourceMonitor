using System.Windows.Controls;
using LightSourceMonitor.ViewModels;

namespace LightSourceMonitor.Views;

public partial class StabilityPage : UserControl
{
    public StabilityPage()
    {
        InitializeComponent();
    }

    private void ChannelGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is StabilityViewModel vm && ChannelGrid.SelectedItem is StabilityChannelItemViewModel selected)
            vm.SelectedChannel = selected;
    }
}
