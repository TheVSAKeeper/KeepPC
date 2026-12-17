using System.Windows.Automation;
using System.Windows;
using KeepShell.Views.Controls;
using System.Windows.Controls;

namespace KeepPC.Wpf.Views;

internal static class MenuChoices
{
    internal static MenuItem Choice(string title, bool selected, Action<bool> change)
    {
        // KeepShell presents the header without a native checkmark gutter.
        var item = new MenuItem { IsCheckable = true, IsChecked = selected };
        AutomationProperties.SetName(item, title);
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = new VectorIcon
        {
            Glyph = IconKind.Check,
            Width = 14,
            Height = 14,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = selected ? Visibility.Visible : Visibility.Hidden
        };
        mark.SetResourceReference(Control.ForegroundProperty, "Accent.Text");
        header.Children.Add(mark);
        header.Children.Add(new TextBlock { Text = title });
        item.Header = header;
        item.Click += (_, _) =>
        {
            mark.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Hidden;
            change(item.IsChecked);
        };
        return item;
    }
}
