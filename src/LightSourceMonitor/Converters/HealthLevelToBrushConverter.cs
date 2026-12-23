using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using LightSourceMonitor.Models;

namespace LightSourceMonitor.Converters;

public sealed class HealthLevelToBrushConverter : IValueConverter
{
    private static readonly Brush NormalBrush = Frozen(Color.FromRgb(0x00, 0xE6, 0x76));
    private static readonly Brush WarningBrush = Frozen(Color.FromRgb(0xFF, 0xAB, 0x00));
    private static readonly Brush CriticalBrush = Frozen(Color.FromRgb(0xFF, 0x17, 0x44));
    private static readonly Brush DisabledBrush = Frozen(Color.FromRgb(0x61, 0x61, 0x61));
    private static readonly Brush UnknownBrush = Frozen(Color.FromRgb(0x78, 0x90, 0x9C));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RuntimeHealthLevel level
            ? level switch
            {
                RuntimeHealthLevel.Normal => NormalBrush,
                RuntimeHealthLevel.Warning => WarningBrush,
                RuntimeHealthLevel.Critical => CriticalBrush,
                RuntimeHealthLevel.Disabled => DisabledBrush,
                _ => UnknownBrush
            }
            : UnknownBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
