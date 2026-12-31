using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf.Views;

public partial class ArchiveView : UserControl
{
    public ArchiveView() => InitializeComponent();

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (DataContext is not ArchiveViewModel view) return;
        if (IsVisible) _ = view.EnsureAsync();
        else view.Cancel();
    }

    private void ContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.OldValue is ArchiveViewModel previous) previous.Cancel();
        if (IsVisible && args.NewValue is ArchiveViewModel view) _ = view.EnsureAsync();
    }

    private void ChooseMinute(object sender, MouseButtonEventArgs args)
    {
        if (DataContext is ArchiveViewModel { Minutes.Length: > 0 } view)
            view.Minute = view.Minutes[Daily.Hit(args.GetPosition(Daily), view.Minutes.Length - 1).Sample];
    }

    private void ChooseTime(object sender, MouseButtonEventArgs args)
    {
        if (DataContext is ArchiveViewModel { HasData: true } view)
            view.Cursor = Detail.Hit(args.GetPosition(Detail), view.Last).Sample;
    }

    private void KeyPressed(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
        args.Handled = true;
        Search.Focus();
        Search.SelectAll();
    }
}
