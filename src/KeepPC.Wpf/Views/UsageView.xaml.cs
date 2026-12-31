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
        else
        {
            Dismiss();
            view.Cancel();
        }
    }

    private void ContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (IsVisible && args.NewValue is UsageViewModel view) _ = view.EnsureAsync();
    }

    private void ConfirmClear(object sender, RoutedEventArgs args)
    {
        ContentPanel.IsEnabled = false;
        Confirmation.Visibility = Visibility.Visible;
        CancelButton.Focus();
    }

    private void Dismiss()
    {
        ContentPanel.IsEnabled = true;
        Confirmation.Visibility = Visibility.Collapsed;
    }

    private void CancelClear(object sender, RoutedEventArgs args)
    {
        Dismiss();
        ClearButton.Focus();
    }

    private void KeyPressed(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (args.Key != System.Windows.Input.Key.Escape || !Confirmation.IsVisible) return;
        args.Handled = true;
        CancelClear(sender, args);
    }

    private void ClearHistory(object sender, RoutedEventArgs args)
    {
        Dismiss();
        if (DataContext is UsageViewModel view) _ = view.ClearAsync();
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
