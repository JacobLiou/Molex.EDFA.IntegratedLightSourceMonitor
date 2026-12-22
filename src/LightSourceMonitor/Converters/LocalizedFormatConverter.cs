using System.Globalization;
using System.Windows.Data;

namespace LightSourceMonitor.Converters;

/// <summary>
/// 绑定值 × 本地化格式串：ConverterParameter 传资源 key，格式串以 {0} 占位当前绑定值。
/// 例：Text="{Binding Count, Converter={StaticResource LocFormat}, ConverterParameter=Overview.DeviceCount}"。
/// 页面随语言切换重建时重新求值；静态词典热切换路径由 DynamicResource 承担。
/// </summary>
public class LocalizedFormatConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = parameter as string ?? string.Empty;
        var format = Services.Localization.L10n.Get(key);
        try
        {
            return string.Format(format, value);
        }
        catch (FormatException)
        {
            return format;
        }
    }

    public object ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
