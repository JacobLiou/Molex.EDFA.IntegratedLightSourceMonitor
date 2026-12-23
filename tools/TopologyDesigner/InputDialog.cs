using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TopologyDesigner;

/// <summary>极简文本输入对话框（自定义设备类型 Key 等）。</summary>
public sealed class InputDialog : Window
{
    private readonly TextBox _textBox = new() { Padding = new Thickness(4, 2, 4, 2) };

    private InputDialog(string title, string prompt, string defaultValue)
    {
        Title = title;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x2F));

        var ok = new Button { Content = "确定", Padding = new Thickness(16, 4, 16, 4), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", Padding = new Thickness(16, 4, 16, 4), IsCancel = true };
        ok.Click += (_, _) => DialogResult = true;
        _textBox.Text = defaultValue;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = prompt,
            Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0x98, 0xB0)),
            Margin = new Thickness(0, 0, 0, 6)
        });
        panel.Children.Add(_textBox);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>弹出输入框；确定返回输入文本（可空），取消返回 null。</summary>
    public static string? Prompt(string title, string prompt, string defaultValue = "")
    {
        var dialog = new InputDialog(title, prompt, defaultValue)
        {
            Owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        };
        return dialog.ShowDialog() == true ? dialog._textBox.Text : null;
    }
}
