using System.Windows.Controls;
using LightSourceMonitor.ViewModels;

namespace LightSourceMonitor.Views;

public partial class TopologyPage : UserControl
{
    public TopologyPage()
    {
        InitializeComponent();
    }

    /// <summary>光路画布空白点击 = 清除影响面高亮（OriginalSource 为画布自身才算空白）。</summary>
    private void OpticalCanvas_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender) && DataContext is TopologyViewModel vm)
            vm.ClearImpactCommand.Execute(null);
    }
}
