using System.Globalization;
using System.Windows.Data;

namespace KeepPC.Wpf;

public sealed class ResourceHeight : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [double height, int count, double font] && count > 0
            ? Math.Clamp(Math.Floor((height - 2) / count), 0, 6 * font) : 0d;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
