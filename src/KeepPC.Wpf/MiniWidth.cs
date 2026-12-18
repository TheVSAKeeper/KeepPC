using System.Globalization;
using System.Windows.Data;

namespace KeepPC.Wpf;

public sealed class MiniWidth : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width ? Math.Clamp(width - 135, 26, 68) : 42d;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
