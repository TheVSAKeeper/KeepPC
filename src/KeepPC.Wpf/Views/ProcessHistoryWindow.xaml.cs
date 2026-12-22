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
        if (Picker.IsVisible)
        {
            ClosePicker();
            return;
        }
        Choices.Children.Clear();
        FitToPeak.IsChecked = _view.FitToPeak;
        foreach (var measure in _view.Measures)
        {
            var choice = new CheckBox
            {
                Content = measure.Title,
                ToolTip = measure.Hint,
                Tag = measure,
                IsChecked = _view.Chosen.Contains(measure),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 5, 4, 5)
            };
            choice.Click += (_, _) => UpdateCount();
            Choices.Children.Add(choice);
        }
        UpdateCount();
        Filters.IsEnabled = false;
        HistoryContent.Visibility = Visibility.Hidden;
        Picker.Visibility = Visibility.Visible;
        AllCharts.Focus();
    }

    private HistoryMeasure[] CheckedMeasures() => Choices.Children.OfType<CheckBox>()
        .Where(choice => choice.IsChecked == true).Select(choice => (HistoryMeasure)choice.Tag).ToArray();

    private void UpdateCount()
    {
        int count = CheckedMeasures().Length;
        SelectionCount.Text = $"Выбрано {count} из {_view.Measures.Count}";
        ApplyCharts.IsEnabled = count > 0;
    }

    private void SetChoices(IReadOnlyList<HistoryMeasure> measures)
    {
        foreach (var choice in Choices.Children.OfType<CheckBox>())
            choice.IsChecked = measures.Contains((HistoryMeasure)choice.Tag);
        UpdateCount();
    }

    private void SelectAllCharts(object sender, RoutedEventArgs args) => SetChoices(_view.Measures);
    private void ClearCharts(object sender, RoutedEventArgs args) => SetChoices([]);
    private void MatchTable(object sender, RoutedEventArgs args) => SetChoices([_view.Measure]);

    private void ApplySelection(object sender, RoutedEventArgs args)
    {
        _view.ChooseCharts(CheckedMeasures(), FitToPeak.IsChecked == true);
        ClosePicker();
    }

    private void CancelSelection(object sender, RoutedEventArgs args) => ClosePicker();

    private void ClosePicker()
    {
        Picker.Visibility = Visibility.Collapsed;
        Filters.IsEnabled = true;
        HistoryContent.Visibility = Visibility.Visible;
        ChartPicker.Focus();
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
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            if (Picker.IsVisible) ClosePicker();
            else Close();
            return;
        }
        if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            args.Handled = true;
            if (Picker.IsVisible) ClosePicker();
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
