using System.Windows;

namespace LightSourceDeviceTester;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void Window_Closed(object sender, EventArgs e)
    {
        WbaView.Dispose();
        PdView.Dispose();
        WmView.Dispose();
    }
}
