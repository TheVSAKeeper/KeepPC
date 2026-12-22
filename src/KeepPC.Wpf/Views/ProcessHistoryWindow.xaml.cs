using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class ProcessHistoryWindow : Window
{
    private readonly ProcessHistoryViewModel _view;

    internal ProcessHistoryWindow(Window owner, ProcessHistoryViewModel view)
    {
        _view = view;
        InitializeComponent();
        WindowChromeTheming.Attach(this);
        Owner = owner;
        DataContext = view;
    }

    internal static void Open(DependencyObject source, ProcessInstance? instance = null,
        ProcessMetric metric = ProcessMetric.Cpu, ProcessWindow? at = null)
    {
        if (GetWindow(source) is not MainWindow main) return;
        var view = new ProcessHistoryViewModel(main.Feed.ReadProcessesAsync, metric, main.Feed.Labels.For);
        var dialog = new ProcessHistoryWindow(main, view);
        dialog.Loaded += (_, _) => _ = dialog.LoadPeriodAsync(instance, at);
        dialog.ShowDialog();
    }

    private async Task LoadPeriodAsync(ProcessInstance? instance, ProcessWindow? at)
    {
        await _view.OpenAsync(instance, at);
        if (IsVisible && _view.Selected != null) Table.ScrollIntoView(_view.Selected);
    }

    private void ChooseCharts(object sender, RoutedEventArgs args)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = (Button)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        var choices = _view.Measures.Select(measure => new MenuItem
        {
            Header = measure.Title,
            ToolTip = measure.Hint,
            Tag = measure,
            IsCheckable = true,
            IsChecked = _view.Chosen.Contains(measure),
            StaysOpenOnClick = true
        }).ToArray();
        var all = new MenuItem { Header = "Все графики", StaysOpenOnClick = true };
        var single = new MenuItem { Header = $"Только показатель таблицы ({_view.Measure.Title})", StaysOpenOnClick = true };
        menu.Items.Add(all);
        menu.Items.Add(single);
        menu.Items.Add(new Separator());
        foreach (var choice in choices)
        {
            menu.Items.Add(choice);
            choice.Click += (_, _) =>
            {
                if (!choices.Any(item => item.IsChecked)) choice.IsChecked = true;
            };
        }
        all.Click += (_, _) =>
        {
            foreach (var item in choices) item.IsChecked = true;
            menu.IsOpen = false;
        };
        single.Click += (_, _) =>
        {
            foreach (var item in choices) item.IsChecked = Equals(item.Tag, _view.Measure);
            menu.IsOpen = false;
        };
        menu.Closed += (_, _) =>
        {
            var selected = choices.Where(item => item.IsChecked).Select(item => (HistoryMeasure)item.Tag).ToArray();
            if (!selected.SequenceEqual(_view.Chosen)) _view.ChooseCharts(selected);
        };
        menu.IsOpen = true;
    }

    private void ChoosePoint(object sender, MouseButtonEventArgs args)
    {
        if (sender is TraceGraph graph && _view.HasPeriod)
            _view.Seek(graph.Hit(args.GetPosition(graph), _view.LastIndex).Sample);
    }

    private void SelectRow(object sender, SelectionChangedEventArgs args)
    {
        if (Table.SelectedItem is ProcessHistoryRow row) _view.Select(row);
    }

    private void KeyPressed(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape) Close();
        if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            args.Handled = true;
            Search.Focus();
            Search.SelectAll();
        }
    }

    private void InspectClick(object sender, MouseButtonEventArgs args)
    {
        if (args.ClickCount == 2 && sender is Grid { DataContext: ProcessHistoryRow row })
        {
            args.Handled = true;
            _ = InspectAsync(row);
        }
    }

    private void InspectKey(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || args.OriginalSource is Button) return;
        args.Handled = true;
        InspectSelected(sender, args);
    }

    private void InspectSelected(object sender, RoutedEventArgs args)
    {
        if (_view.Selected != null) _ = InspectAsync(_view.Selected);
    }

    private async Task InspectAsync(ProcessHistoryRow row)
    {
        if (_view.Grouped)
        {
            _view.Search = row.Statistic.Name;
            _view.Grouped = false;
            return;
        }
        if (!IsVisible || await _view.InspectAsync(row) is not { } sample || !IsVisible) return;
        await ProcessPropertiesWindow.OpenAsync(this, sample.Entry, sample.Time, preferOriginal: true, family: sample.Family);
    }

    private void WindowClosed(object? sender, EventArgs args) => _view.Close();
}
