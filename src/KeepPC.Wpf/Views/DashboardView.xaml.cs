using System.Windows.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class DashboardView : UserControl, IView<DashboardViewModel>
{
    public DashboardView() => InitializeComponent();

    public static readonly DependencyProperty NarrowLeadersProperty = DependencyProperty.Register(
        nameof(NarrowLeaders), typeof(bool), typeof(DashboardView));
    public bool NarrowLeaders => (bool)GetValue(NarrowLeadersProperty);

    private void FitLeaderHeading(object sender, SizeChangedEventArgs args) =>
        SetValue(NarrowLeadersProperty, args.NewSize.Width < 24 * FontSize);

    private void ToggleTraffic(object sender, RoutedEventArgs args)
    {
        if (DataContext is not DashboardViewModel { Network: { } network }) return;
        network.Expanded = !network.Expanded;
        LeaderList.ScrollToHome();
    }

    private void FitHeader(object sender, SizeChangedEventArgs args)
    {
        bool stacked = args.NewSize.Width < 21 * FontSize;
        DockPanel.SetDock(PlotButtons, stacked ? Dock.Bottom : Dock.Right);
        PlotButtons.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void FitScale(object sender, SizeChangedEventArgs args)
    {
        var panel = (DockPanel)sender;
        var scale = (TextBlock)panel.Children[0];
        DockPanel.SetDock(scale, args.NewSize.Width < 18 * scale.FontSize ? Dock.Bottom : Dock.Right);
    }

    private void FitPlotLabel(object sender, SizeChangedEventArgs args)
    {
        var panel = (DockPanel)sender;
        DockPanel.SetDock(panel.Children[0], args.NewSize.Width < 12 * FontSize ? Dock.Bottom : Dock.Right);
    }

    private void SwitchResource(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not DashboardViewModel { Ready: true } vm || e.Delta == 0) return;
        vm.CycleResource(-e.Delta);
        ResourceRows.ScrollIntoView(vm.Selected);
        e.Handled = true;
    }

    private void Cycle(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not DashboardViewModel { Ready: true } vm) return;
        vm.CycleMode(-e.Delta);
        e.Handled = true;
    }

    private void OpenResource(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu { PlacementTarget: FrameworkElement { DataContext: ResourceRow row } } menu ||
            DataContext is not DashboardViewModel vm || Window.GetWindow(this)?.DataContext is not MonitorShellViewModel shell) return;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = row.MenuTitle, IsEnabled = false });
        menu.Items.Add(new Separator());
        void Add(string title, bool selected, Action<bool> change)
        {
            var item = MenuChoices.Choice(title, selected, change);
            item.StaysOpenOnClick = true;
            menu.Items.Add(item);
        }
        Add("Мини-график", row.MiniOverride ?? shell.Preferences.MiniCharts, value => row.MiniOverride = value);
        Add("Значение", row.ShowValue, value => row.ShowValue = value);
        if (row.DeviceLabel != null) Add("Описание устройства", row.ShowSubtitle, value => row.ShowSubtitle = value);
        var modes = new MenuItem { Header = "Показатель в списке" };
        foreach (var mode in vm.MiniModes(row))
            modes.Items.Add(MenuChoices.Choice(mode.Title, row.MiniKey == mode.Key, _ => vm.SetMiniMode(row, mode.Key)));
        menu.Items.Add(modes);
        menu.Items.Add(new Separator());
        var hide = new MenuItem { Header = "Скрыть ресурс", IsEnabled = vm.Rows.Count > 1 };
        hide.Click += (_, _) => vm.SetResource(row, false);
        menu.Items.Add(hide);
        var reset = new MenuItem { Header = "Сбросить настройки строки" };
        reset.Click += (_, _) =>
        {
            row.MiniOverride = null;
            row.ShowValue = true;
            row.ShowSubtitle = row.Subtitle != null;
            vm.SetMiniMode(row, "overview");
        };
        menu.Items.Add(reset);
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

    private void OpenGraph(object sender, ContextMenuEventArgs args)
    {
        if (sender is TraceGraph graph) PrepareGraphMenu(graph, args.CursorLeft < 0 ? null : Mouse.GetPosition(graph));
    }

    internal void PrepareGraphMenu(TraceGraph graph, Point? location)
    {
        if (graph.ContextMenu is not { } menu || DataContext is not DashboardViewModel vm) return;
        FillCards(menu, graph: true);
        // Keep the sample under the pointer even if the live chart advances while the menu is open.
        int index = location.HasValue ? graph.Hit(location.Value, vm.LastIndex).Sample : vm.Cursor;
        var history = new MenuItem { Header = "Замер недоступен", IsEnabled = false };
        if (vm.ProcessesAt(index) is { } at)
        {
            history.Header = $"Все процессы в {at.Time.LocalDateTime:HH:mm:ss}…";
            history.IsEnabled = true;
            history.Click += (_, _) => ProcessHistoryWindow.Open(this, metric: at.Metric, at: at.Window);
        }
        menu.Items.Insert(0, history);
        if (graph.Series is not { Processors.Count: > 0 } chart ||
            Window.GetWindow(this)?.DataContext is not MonitorShellViewModel shell) return;

        var preferences = shell.Preferences;
        var modes = new MenuItem
        {
            Header = "Раскраска сетки ЦП",
            ToolTip = new ToolTip { MaxWidth = 340, Content = new TextBlock { Text = CpuGridTintOption.Hint, TextWrapping = TextWrapping.Wrap } }
        };
        var cores = chart.Processors.Select(line => line.Affinity);
        foreach (var option in preferences.CpuGridTintModes)
        {
            var item = MenuChoices.Choice(option.Title, preferences.CpuGridTintMode == option.Mode,
                _ => preferences.CpuGridTintMode = option.Mode);
            if (CpuGridTintOption.Reason(cores, option.Mode) is { } reason)
            {
                item.IsEnabled = false;
                item.ToolTip = reason;
                ToolTipService.SetShowOnDisabled(item, true);
                AutomationProperties.SetHelpText(item, reason);
            }
            modes.Items.Add(item);
        }
        menu.Items.Insert(0, modes);
        var strength = new MenuItem { Header = "Интенсивность цвета", IsEnabled = preferences.CpuGridTintMode != CpuGridTintMode.None };
        foreach (var option in preferences.CpuGridTintStrengths)
            strength.Items.Add(MenuChoices.Choice(option.Value, preferences.CpuGridTintStrength == option.Key,
                _ => preferences.CpuGridTintStrength = option.Key));
        menu.Items.Insert(1, strength);
        menu.Items.Insert(2, new Separator());
        if (!preferences.IsAdministrator)
            menu.Items.Insert(2, new MenuItem { Header = "Перезапустить от имени администратора", Command = preferences.RestartAsAdministratorCommand });
    }

    private void HistoryAtPoint(object sender, RoutedEventArgs args)
    {
        if (DataContext is DashboardViewModel vm && vm.ProcessesAt(vm.Cursor) is { } at)
            ProcessHistoryWindow.Open(this, metric: at.Metric, at: at.Window);
    }

    private void OpenLeaders(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu menu || Window.GetWindow(this)?.DataContext is not MonitorShellViewModel shell) return;
        var settings = shell.Preferences;
        menu.Items.Clear();
        var count = new MenuItem { Header = $"Число процессов · {settings.LeaderCount}" };
        foreach (var value in settings.LeaderCounts)
            count.Items.Add(MenuChoices.Choice(value.ToString(), settings.LeaderCount == value, _ => settings.LeaderCount = value));
        menu.Items.Add(count);
        menu.Items.Add(MenuChoices.Choice("Показывать PID", settings.LeaderPid, value => settings.LeaderPid = value));
        menu.Items.Add(MenuChoices.Choice("Компактные строки", settings.DenseLeaders, value => settings.DenseLeaders = value));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuChoices.Choice("Процессы ПК под графиком", settings.ShowLeaders, value => settings.ShowLeaders = value));
    }

    private void OpenCards(object sender, RoutedEventArgs args)
    {
        if (sender is ContextMenu menu) FillCards(menu, graph: false);
    }

    private void FillCards(ContextMenu menu, bool graph)
    {
        menu.Items.Clear();
        if (DataContext is not DashboardViewModel { Selected: { } row } vm) return;
        if (Window.GetWindow(this)?.DataContext is MonitorShellViewModel shell)
        {
            menu.Items.Add(MenuChoices.Choice("Ползунок времени", shell.Preferences.ShowTimeline, value => shell.Preferences.ShowTimeline = value));
            menu.Items.Add(MenuChoices.Choice("Процессы ПК под графиком", shell.Preferences.ShowLeaders, value => shell.Preferences.ShowLeaders = value));
            menu.Items.Add(new Separator());
        }
        if (row.GraphicsOptions.Length > 0)
        {
            var plots = new MenuItem { Header = "Графики видеокарты" };
            foreach (var mode in row.GraphicsOptions)
            {
                var choice = MenuChoices.Choice(mode.Title, row.GraphicsPlots.Any(p => p.Mode == mode),
                    value => vm.SetGraphics(mode, value));
                choice.StaysOpenOnClick = true;
                plots.Items.Add(choice);
            }
            menu.Items.Add(plots);
            menu.Items.Add(new Separator());
        }
        var items = menu.Items;
        if (graph)
        {
            var cards = new MenuItem { Header = "Карточки показателей" };
            menu.Items.Add(cards);
            items = cards.Items;
        }
        foreach (var field in row.Fields.Cards)
        {
            var item = MenuChoices.Choice(field.Title, vm.Visible(field), value => vm.SetCard(field, value));
            item.StaysOpenOnClick = true;
            items.Add(item);
        }
        items.Add(new Separator());
        var reset = new MenuItem { Header = "Сбросить карточки" };
        reset.Click += (_, _) =>
        {
            foreach (var field in row.Fields.Cards) vm.SetCard(field, field.DefaultVisible);
        };
        items.Add(reset);
    }

    private void HoldLeaders(object sender, MouseEventArgs args)
    {
        if (DataContext is DashboardViewModel vm) vm.HoldLeaders(Rankings.IsMouseOver);
    }

    private void FitLeaders(object sender, SizeChangedEventArgs args)
    {
        if (LeaderList == null || LeaderMeasure.ActualHeight <= 0) return;
        double height = DashboardScroll.ActualHeight - PlotRow.MinHeight - PlotHeader.ActualHeight - PlotFooter.ActualHeight;
        double row = LeaderMeasure.ActualHeight;
        LeaderList.MaxHeight = Math.Max(1, Math.Floor(height / row)) * row;
    }

    private void OpenLeader(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button || DataContext is not DashboardViewModel vm) return;
        var entry = button.DataContext switch
        {
            Leader leader => leader.Entry,
            NetworkReading reading => reading.Entry,
            _ => null
        };
        if (entry != null) _ = ProcessPropertiesWindow.OpenAsync(this, entry, vm.LeaderTime, vm.Paused);
    }

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        if (sender is TraceGraph graph && DataContext is DashboardViewModel vm) vm.Seek(graph.Hit(e.GetPosition(graph), vm.LastIndex).Sample);
    }

    private void Hover(object sender, MouseEventArgs e)
    {
        if (sender is not TraceGraph graph || DataContext is not DashboardViewModel vm) return;
        var hit = graph.Hit(e.GetPosition(graph), vm.LastIndex);
        vm.Hover(hit.Sample, hit.Processor, graph.Series);
    }

    private void LeaveGraph(object sender, MouseEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Hover(null);
    }
}
