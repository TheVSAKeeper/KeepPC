using System.Globalization;
using System.Windows;
using System.Windows.Data;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf.Views;

public sealed class CpuGridTintModeConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] is not CpuGridTintMode mode) return CpuGridTintMode.Auto;
        if (mode is CpuGridTintMode.Auto or CpuGridTintMode.None) return mode;
        return values[1] is ChartSeries { Processors.Count: > 0 } chart &&
            CpuGridTintOption.Reason(chart.Processors.Select(line => line.Affinity), mode) == null
            ? mode : CpuGridTintMode.None;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public static class CpuGridSettingsSource
{
    public static readonly DependencyProperty DashboardProperty = DependencyProperty.RegisterAttached(
        "Dashboard", typeof(DashboardViewModel), typeof(CpuGridSettingsSource), new PropertyMetadata(null, DashboardChanged));

    public static DashboardViewModel? GetDashboard(FrameworkElement element) =>
        (DashboardViewModel?)element.GetValue(DashboardProperty);

    public static void SetDashboard(FrameworkElement element, DashboardViewModel? value) =>
        element.SetValue(DashboardProperty, value);

    private static void DashboardChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        element.DataContextChanged -= ApplyDashboard;
        if (args.NewValue != null) element.DataContextChanged += ApplyDashboard;
        ApplyDashboard(element, default);
    }

    private static void ApplyDashboard(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: PreferencesViewModel preferences } element)
            preferences.ObserveCpuDashboard(GetDashboard(element));
    }
}
