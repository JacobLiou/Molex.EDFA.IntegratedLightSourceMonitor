using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightSourceMonitor.ViewModels;

namespace LightSourceMonitor.Views;

public partial class TrendPage : UserControl
{
    public TrendPage()
    {
        InitializeComponent();
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TrendViewModel vm) return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG Image|*.png",
            DefaultExt = ".png",
            FileName = vm.SelectedTrendSubTabIndex switch
            {
                0 => $"trend_pd_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                1 => $"trend_wm_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                _ => $"trend_wba_{DateTime.Now:yyyyMMdd_HHmmss}.png"
            }
        };

        if (AppDialog.ShowDialog(dialog) != true) return;

        var target = vm.SelectedTrendSubTabIndex switch
        {
            0 => (FrameworkElement)PdChartHost,
            1 => WmChartsHost,
            _ => WbaChartsHost
        };

        try
        {
            target.UpdateLayout();
            var dpi = 96.0 * 2;
            var w = target.ActualWidth;
            var h = target.ActualHeight;
            if (w <= 0 || h <= 0)
            {
                vm.StatusText = Services.Localization.L10n.Get("Trend.PngInvalidArea");
                return;
            }

            var rtb = new RenderTargetBitmap(
                (int)(w * 2), (int)(h * 2),
                dpi, dpi, PixelFormats.Pbgra32);

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x3D)),
                    null, new Rect(0, 0, w, h));
            }

            rtb.Render(dv);
            rtb.Render(target);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));

            using var fs = new FileStream(dialog.FileName, FileMode.Create);
            encoder.Save(fs);

            vm.StatusText = Services.Localization.L10n.GetFormat("Trend.PngExported", dialog.FileName);
        }
        catch (Exception ex)
        {
            vm.StatusText = Services.Localization.L10n.GetFormat("Trend.PngExportFailed", ex.Message);
        }
    }
}
