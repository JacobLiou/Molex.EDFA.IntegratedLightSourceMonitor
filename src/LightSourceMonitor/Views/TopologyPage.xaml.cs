using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LightSourceMonitor.ViewModels;

namespace LightSourceMonitor.Views;

public partial class TopologyPage : UserControl
{
    public TopologyPage()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private TopologyEditorViewModel? Editor => (DataContext as TopologyViewModel)?.Editor;

    /// <summary>Delete 删除所选（工程态）；ESC 取消连线。Thumb 拖动的标准事件转发（非命令可表达）。</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var editor = Editor;
        if (editor is null)
            return;

        if (e.Key == Key.Delete)
        {
            editor.DeleteSelectionCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && editor.IsLinkMode)
        {
            editor.ClearLinkState();
            e.Handled = true;
        }
    }

    private void EditNode_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is Thumb { DataContext: TopologyNodeEditViewModel node })
            Editor?.BeginDrag(node);
    }

    private void EditNode_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is Thumb { DataContext: TopologyNodeEditViewModel node })
            Editor?.Drag(node, e.HorizontalChange, e.VerticalChange);
    }

    private void EditLink_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Shapes.Line { DataContext: TopologyLinkEditViewModel link })
            Editor?.SelectLinkCommand.Execute(link);
    }

    /// <summary>光路画布空白点击 = 清除影响面高亮（OriginalSource 为画布自身才算空白）。</summary>
    private void OpticalCanvas_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender) && DataContext is TopologyViewModel vm)
            vm.ClearImpactCommand.Execute(null);
    }
}
