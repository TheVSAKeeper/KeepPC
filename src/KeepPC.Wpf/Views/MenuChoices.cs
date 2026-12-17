using System.Windows.Automation;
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
        var mark = new TextBlock { Text = selected ? "✓" : "", Width = 23 };
        mark.SetResourceReference(Control.ForegroundProperty, "Accent.Text");
        header.Children.Add(mark);
        header.Children.Add(new TextBlock { Text = title });
        item.Header = header;
        item.Click += (_, _) =>
        {
            mark.Text = item.IsChecked ? "✓" : "";
            change(item.IsChecked);
        };
        return item;
    }
}
