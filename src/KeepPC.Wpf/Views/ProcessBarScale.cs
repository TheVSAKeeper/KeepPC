using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace KeepPC.Wpf.Views;

public sealed class ProcessBarScale : IValueConverter
{
    private static readonly ScaleTransform[] Scales = Enumerable.Range(0, 101).Select(percent =>
    {
        var scale = new ScaleTransform(percent / 100d, 1);
        scale.Freeze();
        return scale;
    }).ToArray();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Scales[value is double ratio ? (int)Math.Round(Math.Clamp(ratio, 0, 1) * 100) : 0];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
