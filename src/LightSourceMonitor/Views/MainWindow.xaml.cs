using System.Windows;
using LightSourceMonitor.ViewModels;

namespace LightSourceMonitor.Views;

public partial class MainWindow
{
    public MainWindow(MainViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.NavigateTo(0);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        var confirmed = AppDialog.Confirm(
            Services.Localization.L10n.Get("App.ExitConfirmTitle"),
            Services.Localization.L10n.Get("App.ExitConfirmText"));

        if (!confirmed)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }
}
