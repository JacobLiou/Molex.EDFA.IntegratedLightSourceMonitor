using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class MainWindow : Window
{
    private readonly DesignerViewModel _viewModel = new();

    public MainWindow(string[] args)
    {
        InitializeComponent();
        DataContext = _viewModel;

        // 启动参数：[布局JSON路径]（可选）——直接打开指定布局
        if (args.Length > 0 && File.Exists(args[0]))
            _viewModel.OpenFile(args[0]);
    }

    /// <summary>Delete 删除所选；ESC 取消连线。Thumb 拖动的标准事件转发（非命令可表达）。</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            _viewModel.DeleteSelectionCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsLinkMode)
        {
            _viewModel.ClearLinkState();
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel.SaveCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void EditNode_DragStarted(object sender, DragStartedEventArgs e)
    {
        App.Log($"DragStarted fired (sender={sender?.GetType().Name}, delta=({e.HorizontalChange},{e.VerticalChange}))");
        if (sender is Thumb { DataContext: DesignerNodeViewModel node })
            _viewModel.BeginDrag(node);
    }

    private void EditNode_DragDelta(object sender, DragDeltaEventArgs e)
    {
        App.Log($"DragDelta fired (delta=({e.HorizontalChange},{e.VerticalChange}))");
        if (sender is Thumb { DataContext: DesignerNodeViewModel node })
            _viewModel.Drag(node, e.HorizontalChange, e.VerticalChange);
    }

    private void EditLink_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Shapes.Line { DataContext: DesignerLinkViewModel link })
            _viewModel.SelectLinkCommand.Execute(link);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_viewModel.IsDirty)
        {
            var result = MessageBox.Show(
                "布局有未保存的修改，确定退出？", "未保存的修改",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                e.Cancel = true;
        }
    }
}
