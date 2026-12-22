using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using LightSourceMonitor.Services.Topology;

namespace LightSourceMonitor.Converters;

/// <summary>
/// 拓扑区带 → 画刷（与拓扑页图例配色一致：None=灰、Normal=暗绿、Approach=黄、Violation=红）。
/// 用于光路图元（分光器/工位/机柜边框）的边框着色。
/// </summary>
public class TopologyZoneToBrushConverter : IValueConverter
{
    private static readonly Brush NoneBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x55));
    private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x8B, 0x6A));
    private static readonly Brush ApproachBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xAB, 0x00));
    private static readonly Brush ViolationBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x17, 0x44));

    static TopologyZoneToBrushConverter()
    {
        NoneBrush.Freeze();
        NormalBrush.Freeze();
        ApproachBrush.Freeze();
        ViolationBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is TopologyZone zone
            ? zone switch
            {
                TopologyZone.Normal => NormalBrush,
                TopologyZone.Approach => ApproachBrush,
                TopologyZone.Violation => ViolationBrush,
                _ => NoneBrush
            }
            : NoneBrush;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
