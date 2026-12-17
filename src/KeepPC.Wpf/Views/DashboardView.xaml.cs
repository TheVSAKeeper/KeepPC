using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class DashboardView : UserControl, IView<DashboardViewModel>
{
    public DashboardView() => InitializeComponent();

    private void FitCards(object sender, SizeChangedEventArgs args)
    {
        if (sender is System.Windows.Controls.Primitives.UniformGrid grid)
            grid.Columns = Math.Max(1, (int)(args.NewSize.Width / 124));
    }

    private void Cycle(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not DashboardViewModel { Ready: true } vm) return;
        vm.CycleMode(-e.Delta);
        e.Handled = true;
    }

    private void OpenResources(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu menu || DataContext is not DashboardViewModel vm) return;
        menu.Items.Clear();
        if (Window.GetWindow(this)?.DataContext is MonitorShellViewModel shell)
        {
            menu.Items.Add(MenuChoices.Choice("Мини-графики", shell.Preferences.MiniCharts, value => shell.Preferences.MiniCharts = value));
            menu.Items.Add(new Separator());
        }
        var choices = new List<MenuItem>();
        void UpdateEnabled()
        {
            foreach (var choice in choices)
                choice.IsEnabled = !choice.IsChecked || vm.Rows.Count > 1;
        }
        var resources = vm.Resources;
        foreach (var row in resources)
        {
            var item = MenuChoices.Choice(row.MenuTitle, vm.Rows.Contains(row), value =>
            {
                if (resources != vm.Resources)
                {
                    menu.IsOpen = false;
                    return;
                }
                vm.SetResource(row, value);
                UpdateEnabled();
            });
            item.StaysOpenOnClick = true;
            choices.Add(item);
            menu.Items.Add(item);
        }
        UpdateEnabled();
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Показать все ресурсы" };
        reset.Click += (_, _) => vm.ShowAllResources();
        menu.Items.Add(reset);
    }

    private void OpenCards(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu menu || DataContext is not DashboardViewModel { Selected: { } row } vm) return;
        menu.Items.Clear();
        if (Window.GetWindow(this)?.DataContext is MonitorShellViewModel shell)
        {
            menu.Items.Add(MenuChoices.Choice("Ползунок времени", shell.Preferences.ShowTimeline, value => shell.Preferences.ShowTimeline = value));
            menu.Items.Add(new Separator());
        }
        foreach (var field in row.Fields.Cards)
        {
            var item = MenuChoices.Choice(field.Title, vm.Visible(field), value => vm.SetCard(field.Key, value));
            item.StaysOpenOnClick = true;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Сбросить карточки" };
        reset.Click += (_, _) =>
        {
            foreach (var field in row.Fields.Cards) vm.SetCard(field.Key, field.DefaultVisible);
        };
        menu.Items.Add(reset);
    }

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Seek(Graph.Hit(e.GetPosition(Graph), vm.LastIndex).Sample);
    }

    private void Hover(object sender, MouseEventArgs e)
    {
        if (DataContext is not DashboardViewModel vm) return;
        var hit = Graph.Hit(e.GetPosition(Graph), vm.LastIndex);
        vm.Hover(hit.Sample, hit.Processor);
    }

    private void LeaveGraph(object sender, MouseEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Hover(null);
    }
}
