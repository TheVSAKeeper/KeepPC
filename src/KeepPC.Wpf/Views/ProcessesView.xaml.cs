using System.Windows;
using System.Windows.Controls;
using static KeepPC.Wpf.Views.MenuChoices;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class ProcessesView : UserControl, IView<ProcessesViewModel>
{
    public ProcessesView() => InitializeComponent();

    private void OpenColumns(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ProcessesViewModel page || sender is not ContextMenu menu) return;
        menu.Items.Clear();
        if (Window.GetWindow(this)?.DataContext is MonitorShellViewModel shell)
        {
            menu.Items.Add(Choice("Компактный список", shell.Preferences.CompactProcesses, value => shell.Preferences.CompactProcesses = value));
            menu.Items.Add(new Separator());
        }
        foreach (var column in page.Columns)
        {
            var item = Choice(column.Title, column.Visible, value => column.Visible = value);
            item.ToolTip = column.Hint;
            item.StaysOpenOnClick = true;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var units = new MenuItem { Header = "Значения ресурсов" };
        foreach (var column in page.Columns.Where(c => c.SupportsPercent))
        {
            var resource = new MenuItem { Header = column.Title };
            resource.Items.Add(Choice("Проценты", column.Percent, _ => column.Percent = true));
            resource.Items.Add(Choice("Значения", !column.Percent, _ => column.Percent = false));
            units.Items.Add(resource);
        }
        menu.Items.Add(units);
        var reset = new MenuItem { Header = "Сбросить столбцы" };
        reset.Click += (_, _) =>
        {
            foreach (var column in page.Columns)
            {
                column.Visible = column.DefaultVisible;
                column.Percent = false;
            }
        };
        menu.Items.Add(reset);
    }
}
