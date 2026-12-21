using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WanxiangPOS.Desktop.Pos;

/// <summary>
/// 客显三态可见性转换器：Binding DisplayMode，ConverterParameter 传目标状态名，
/// 相等则 Visible，否则 Collapsed。
/// </summary>
public sealed class DisplayModeToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var mode = value as string ?? string.Empty;
        var target = parameter as string ?? string.Empty;
        return string.Equals(mode, target, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
