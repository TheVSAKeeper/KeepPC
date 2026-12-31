using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class ProcessHistoryView : UserControl, IView<HistoryPageViewModel>
{
    public ProcessHistoryView() => InitializeComponent();

    private ProcessHistoryViewModel _view => (ProcessHistoryViewModel)Body.DataContext;

    private void HistoryChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is not ProcessHistoryViewModel || args.OldValue is not ProcessHistoryViewModel) return;
        if (Picker.Visibility == Visibility.Visible) ClosePicker();
        HistoryContent.RowDefinitions[0].Height = new GridLength(1.25, GridUnitType.Star);
        HistoryContent.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
        ChartHeight.Value = 84;
    }

    private void PageLoaded(object sender, RoutedEventArgs args)
    {
        if (DataContext is HistoryPageViewModel { Current: null }) Open(this);
    }

    internal static void Open(DependencyObject source, ProcessInstance? instance = null,
        ProcessMetric metric = ProcessMetric.Cpu, ProcessWindow? at = null)
    {
        if (Window.GetWindow(source) is not MainWindow { DataContext: MonitorShellViewModel shell } main) return;
        if (instance != null || at != null || shell.History.Current == null)
        {
            var view = new ProcessHistoryViewModel(main.Feed.ReadProcessesAsync, metric, main.Feed.Labels.For)
            {
                Usage = (shell.History.Current as ProcessHistoryViewModel)?.Usage ?? new(main.Feed.ReadUsageAsync),
                Archive = main.Feed.Archive is { } archive ? new(archive, main.Feed.Recording) : null
            };
            shell.History.Show(view);
            _ = view.OpenAsync(instance, at);
        }
        shell.NavigateByKey("history");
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
                Margin = new Thickness(4, 1, 0, 1)
            };
            choice.SetResourceReference(FontSizeProperty, "Font.Size.Caption");
            choice.Click += ChangeSelection;
            Choices.Children.Add(choice);
        }
        Filters.IsEnabled = false;
        ProcessList.Visibility = Visibility.Hidden;
        Picker.Visibility = Visibility.Visible;
        AllCharts.Focus();
    }

    private HistoryMeasure[] CheckedMeasures() => Choices.Children.OfType<CheckBox>()
        .Where(choice => choice.IsChecked == true).Select(choice => (HistoryMeasure)choice.Tag).ToArray();

    private void ChangeSelection(object sender, RoutedEventArgs args) =>
        _view.ChooseCharts(CheckedMeasures(), FitToPeak.IsChecked == true);

    private void SetChoices(IReadOnlyList<HistoryMeasure> measures)
    {
        foreach (var choice in Choices.Children.OfType<CheckBox>())
            choice.IsChecked = measures.Contains((HistoryMeasure)choice.Tag);
        _view.ChooseCharts(measures);
    }

    private void SelectAllCharts(object sender, RoutedEventArgs args) => SetChoices(_view.Measures);
    private void ClearCharts(object sender, RoutedEventArgs args) => SetChoices([]);
    private void MatchTable(object sender, RoutedEventArgs args) => SetChoices([_view.Measure]);

    private void HideChoices(object sender, RoutedEventArgs args) => ClosePicker();

    private void ClosePicker()
    {
        Picker.Visibility = Visibility.Collapsed;
        Filters.IsEnabled = true;
        ProcessList.Visibility = Visibility.Visible;
        ChartPicker.Focus();
    }

    private void ChoosePoint(object sender, MouseButtonEventArgs args)
    {
        if (sender is TraceGraph graph && _view.HasPeriod)
            _view.Seek(graph.Hit(args.GetPosition(graph), _view.LastIndex).Sample);
    }

    private void SelectRow(object sender, SelectionChangedEventArgs args)
    {
        if (Table.SelectedItem is not ProcessHistoryRow row) return;
        if (_view.Selected == row) Table.ScrollIntoView(row);
        else _view.Select(row);
    }

    private void KeyPressed(object sender, KeyEventArgs args)
    {
        if (!_view.ShowingProcesses) return;
        if (args.Key == Key.Escape && Picker.IsVisible)
        {
            args.Handled = true;
            ClosePicker();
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

}
