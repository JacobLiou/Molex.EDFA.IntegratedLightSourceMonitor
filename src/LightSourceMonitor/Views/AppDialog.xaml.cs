using System.Windows;

namespace LightSourceMonitor.Views;

/// <summary>
/// 应用自有模态对话框（深色，按钮文案走资源词典，跟随界面语言）。
/// 替代 HandyControl MessageBox：HC 按钮文案来自其内置 resx（本包仅中文，不可随应用语言切换）。
/// </summary>
public partial class AppDialog
{
    private AppDialog(string title, string message, bool showCancel)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        CancelButton.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
    }

    private static AppDialog Create(string title, string message, bool showCancel)
    {
        var owner = GetOwnerWindow();
        var dialog = new AppDialog(title, message, showCancel);
        if (owner is null)
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        else
            dialog.Owner = owner;
        return dialog;
    }

    internal static Window? GetOwnerWindow()
    {
        var application = Application.Current;
        if (application is null) return null;

        return application.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
            ?? (application.MainWindow is { IsVisible: true } mainWindow ? mainWindow : null);
    }

    internal static bool? ShowDialog(Microsoft.Win32.CommonDialog dialog)
    {
        var owner = GetOwnerWindow();
        return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
    }

    /// <summary>确定 / 取消二选一；返回 true = 确定。</summary>
    public static bool Confirm(string title, string message)
    {
        return Create(title, message, showCancel: true).ShowDialog() == true;
    }

    /// <summary>仅确定（信息 / 错误提示）。</summary>
    public static void Alert(string title, string message)
    {
        Create(title, message, showCancel: false).ShowDialog();
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
