using System.Windows;
using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf.Views;

public partial class UsageView : UserControl
{
    public UsageView() => InitializeComponent();

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (DataContext is not UsageViewModel view) return;
        if (IsVisible) _ = view.EnsureAsync();
        else view.Cancel();
    }

    private void ContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (IsVisible && args.NewValue is UsageViewModel view) _ = view.EnsureAsync();
    }

    private void OpenSample(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: UsageDetail { HasSample: true } item } ||
            DataContext is not UsageViewModel view) return;
        var interval = item.Interval;
        ProcessHistoryView.Open(this, new(interval.Pid, interval.Started.UtcTicks),
            at: new(view.SessionId, interval.Sequence, interval.Sequence));
    }
}
