using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KeepPC.Monitor;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf;

public partial class MainWindow : Window
{
    private sealed record Row(Metric Metric, Button Button, TraceGraph Chart, TextBlock Value);

    private readonly CancellationTokenSource _stop = new();
    private readonly SettingsStore? _settings;
    private static readonly WindowPlacementKeys Placement = new("left", "top", "width", "height", "maximized");
    private readonly List<Row> _rows = [];
    private readonly List<(TextBlock Name, TextBlock Pid, TextBlock Value)> _leaders = [];
    private readonly List<HistoryPoint> _points = [];
    private HistoryPoint[] _shown = [];
    private HistoryReport? _report;
    private Metric? _selected;
    private Task? _loop;
    private bool _closing, _paused, _updating, _offline;
    private int _seconds = 60, _sort;
    private int _cursor;
    private readonly Brush _selectedColor = new SolidColorBrush(Color.FromRgb(37, 51, 68));

    internal MainWindow(bool preview = false, bool smoke = false)
    {
        InitializeComponent();
        Copy.IsEnabled = Pause.IsEnabled = Timeline.IsEnabled = false;
        if (preview) return;
        Loaded += (_, _) => _loop ??= WatchAsync(_stop.Token);
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized && !_paused) RefreshScreen(); };
        if (smoke) return;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeepPC");
        Directory.CreateDirectory(folder);
        _settings = new SettingsStore(Path.Combine(folder, "monitor.toml"));
        WindowPlacement.Restore(this, _settings, Placement);
        if (double.IsNaN(Left))
        {
            SourceInitialized += (_, _) => DisplayPlacement.MoveToSecondaryScreen(this);
        }
    }

    private async Task WatchAsync(CancellationToken token)
    {
        var session = new MonitorSession();
        var period = TimeSpan.FromSeconds(1);
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await session.RunAsync(period, TimeSpan.FromMinutes(15), null, token,
                        report => Dispatcher.InvokeAsync(() => Display(report)));
                    return;
                }
                catch (MonitorBusyException)
                {
                    try
                    {
                        while (!token.IsCancellationRequested)
                        {
                            var report = await session.ReadAsync(new HistoryQuery(_report == null ? 900 :
                                Math.Max(2, (int)_report.Period.TotalSeconds * 2), 3, 0), token);
                            Display(report);
                            await Task.Delay(report.Period, token);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException)
                    {
                        ShowError("Нет связи со сборщиком. Повторное подключение…");
                        await Task.Delay(period, token);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ShowError("Сбор прерван. Перезапустите окно.");
            Status.ToolTip = ex.Message;
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_loop != null && !_loop.IsCompleted)
        {
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            _stop.Cancel();
            await _loop;
            await Dispatcher.InvokeAsync(Close);
            return;
        }
        if (_settings != null)
        {
            WindowPlacement.Save(this, _settings, Placement);
            _settings.Dispose();
        }
        _stop.Dispose();
        base.OnClosing(e);
    }

    internal void ShowError(string message)
    {
        _offline = true;
        Status.Text = "Нет данных";
        Status.Foreground = Brushes.LightSalmon;
        Foot.Text = message;
        Foot.ToolTip = message;
        Copy.IsEnabled = false;
    }

    internal void Display(HistoryReport report)
    {
        if (_closing) return;
        if (_report?.SessionId != report.SessionId)
        {
            _points.Clear();
            _paused = false;
            _shown = [];
        }
        _report = report;
        if (report.Samples.Count > 0) _offline = false;
        long last = _points.Count == 0 ? 0 : _points[^1].Sequence;
        _points.AddRange(report.Samples.Where(p => p.Sequence > last));
        while (_points.Count > 0 && _points[0].CapturedAtUtc < report.OldestAvailableUtc) _points.RemoveAt(0);
        if (_paused && _shown.Length > 0 && _shown[_cursor].CapturedAtUtc < report.OldestAvailableUtc)
        {
            Foot.Text = "Замер вышел за пределы истории";
            Copy.IsEnabled = false;
        }
        if (WindowState == WindowState.Minimized) return;
        if (_paused) return;
        RefreshScreen();
    }

    private void RefreshScreen()
    {
        if (_points.Count == 0 || _report == null || _offline) return;
        var latest = _points[^1];
        var metrics = Metric.Available(latest).ToArray();
        if (!_rows.Select(r => r.Metric.Key).SequenceEqual(metrics.Select(m => m.Key)))
        {
            ResourcesList.Children.Clear();
            _rows.Clear();
            foreach (var metric in metrics) AddRow(metric);
            _selected = metrics.FirstOrDefault(m => m.Key == _selected?.Key) ?? metrics[0];
        }
        _shown = _points.Where(p => (latest.CapturedAtUtc - p.CapturedAtUtc).TotalSeconds <= _seconds).ToArray();
        _cursor = _shown.Length - 1;
        _updating = true;
        Timeline.Maximum = _cursor;
        Timeline.Value = _cursor;
        _updating = false;
        Timeline.IsEnabled = _cursor > 0;
        Copy.IsEnabled = Pause.IsEnabled = true;
        foreach (var row in _rows)
        {
            var metric = row.Metric;
            Draw(row.Chart, metric, -1);
        }
        UpdateDetail();
    }

    private void AddRow(Metric metric)
    {
        var button = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 2, 6, 2),
            Style = (Style)FindResource("ResourceRow"),
            Height = 46,
            Margin = new Thickness(0, 1, 0, 1),
            ToolTip = metric.Title
        };
        var grid = new DockPanel();
        var chart = new TraceGraph { Width = 48, Height = 29, Margin = new Thickness(0, 0, 9, 0) };
        DockPanel.SetDock(chart, Dock.Left);
        grid.Children.Add(chart);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = metric.Title, FontSize = 13, FontWeight = FontWeights.SemiBold });
        var value = new TextBlock { Foreground = metric.Color, FontSize = 12 };
        text.Children.Add(value);
        grid.Children.Add(text);
        button.Content = grid;
        button.Click += (_, _) => Select(metric);
        ResourcesList.Children.Add(button);
        _rows.Add(new(metric, button, chart, value));
    }

    private void Select(Metric metric)
    {
        _selected = metric;
        _sort = metric.Sort;
        UpdateDetail();
    }

    private void Draw(TraceGraph graph, Metric metric, int cursor)
    {
        var values = _shown.Select(metric.Read).ToArray();
        var other = metric.Send == null ? null : _shown.Select(metric.Send).ToArray();
        var max = other == null ? 100 : Math.Max(1, Math.Max(values.Max() ?? 0, other.Max() ?? 0));
        graph.Set(values, metric.Color, max, cursor, other);
        if (graph.Detail) Scale.Text = other == null ? "100 %" : Metric.Speed(max);
    }

    private void UpdateDetail()
    {
        if (_selected == null || _shown.Length == 0 || _report == null || _offline) return;
        var point = _shown[_cursor];
        foreach (var row in _rows)
        {
            row.Button.Background = row.Metric == _selected ? _selectedColor : Brushes.Transparent;
            row.Value.Text = row.Metric.Value(point);
            AutomationProperties.SetName(row.Button, row.Metric.Title + " " + row.Value.Text);
        }
        Heading.Text = _selected.Title;
        Heading.ToolTip = Heading.Text;
        Current.Foreground = _selected.Color;
        Current.Text = _selected.Value(point);
        Description.Text = _selected.Describe(point);
        Info.Text = _selected.Detail(point);
        Draw(Graph, _selected, _cursor);
        Status.Text = _paused ? "Пауза" : $"Сейчас   {point.CapturedAtUtc.LocalDateTime:HH:mm:ss}";
        Status.Foreground = _paused ? Brushes.Khaki : Brushes.MediumTurquoise;
        Pause.Content = _paused ? "Продолжить" : "Пауза";
        When.Text = $"{_shown[0].CapturedAtUtc.LocalDateTime:HH:mm:ss}   —   {point.CapturedAtUtc.LocalDateTime:HH:mm:ss}";
        Copy.IsEnabled = point.CapturedAtUtc >= _report.OldestAvailableUtc;
        Foot.Text = Copy.IsEnabled
            ? $"Шаг {_report.Period.TotalSeconds:0.#} с   ·   История {_report.Retention.TotalMinutes:0.#} мин   ·   {point.ProcessCount} процессов"
            : "Замер вышел за пределы истории";
        Foot.ToolTip = Foot.Text;
        Sort.Content = _sort switch { 0 => "По ЦП", 1 => "По памяти", _ => "По вводу-выводу" };
        var entries = _sort switch { 0 => point.TopCpu, 1 => point.TopMemory, _ => point.TopIo };
        while (_leaders.Count < entries.Count)
        {
            var line = new DockPanel { Height = 32 };
            var value = new TextBlock { FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(value, Dock.Right);
            line.Children.Add(value);
            var pid = new TextBlock { Width = 58, Style = (Style)FindResource("Sub") };
            DockPanel.SetDock(pid, Dock.Right);
            line.Children.Add(pid);
            var name = new TextBlock { Margin = new Thickness(0, 0, 6, 0) };
            line.Children.Add(name);
            Processes.Children.Add(line);
            _leaders.Add((name, pid, value));
        }
        for (int i = 0; i < _leaders.Count; i++)
        {
            Processes.Children[i].Visibility = i < entries.Count ? Visibility.Visible : Visibility.Collapsed;
            if (i >= entries.Count) continue;
            var proc = entries[i];
            var amount = _sort switch
            {
                0 => $"{proc.CpuPct:0.#} %",
                1 => $"{proc.PrivateMemoryMb:N0} МБ",
                _ => $"{(proc.ReadKbPerSec + proc.WriteKbPerSec) / 1024:0.##} МБ/с"
            };
            var row = _leaders[i];
            row.Value.Text = amount;
            row.Pid.Text = proc.Pid.ToString();
            row.Name.Text = proc.Name;
            row.Name.ToolTip = proc.Name;
        }
        EmptyLeaders.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Note.Text = _selected.Send != null ? "Сплошная линия показывает приём, пунктирная — отправку." :
            _sort == 2 ? "Ввод-вывод процессов включает операции с кешем и другими устройствами." :
            point.Anomalies.Count > 0 ? $"Предупреждения: {point.Anomalies.Count}. Наведите для подробностей." :
            "Выберите точку на графике для просмотра процессов.";
        Note.ToolTip = string.Join(Environment.NewLine, point.Anomalies.Select(a => a.Summary));
    }

    private void TogglePin(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        Pin.Content = Topmost ? "Открепить" : "Поверх окон";
    }

    private void TogglePause(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        if (_paused) UpdateDetail(); else RefreshScreen();
    }

    private void ToggleRange(object sender, RoutedEventArgs e)
    {
        _seconds = _seconds switch { 60 => 300, 300 => 900, _ => 60 };
        Range.Content = _seconds == 60 ? "60 с" : $"{_seconds / 60} мин";
        _paused = false;
        RefreshScreen();
    }

    private void ChangeSort(object sender, RoutedEventArgs e)
    {
        _sort = (_sort + 1) % 3;
        UpdateDetail();
    }

    private void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || _shown.Length == 0) return;
        _cursor = Math.Clamp((int)Math.Round(e.NewValue), 0, _shown.Length - 1);
        _paused = true;
        UpdateDetail();
    }

    private int Index(MouseEventArgs e) => Math.Clamp((int)Math.Round(e.GetPosition(Graph).X /
        Math.Max(1, Graph.ActualWidth) * (_shown.Length - 1)), 0, _shown.Length - 1);

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        if (_shown.Length == 0) return;
        Timeline.Value = Index(e);
        if (!_paused) TogglePause(sender, e);
    }

    private void Hover(object sender, MouseEventArgs e)
    {
        if (_shown.Length == 0 || _selected == null) return;
        var point = _shown[Index(e)];
        var lead = (_sort switch { 0 => point.TopCpu, 1 => point.TopMemory, _ => point.TopIo }).FirstOrDefault();
        When.Text = $"{point.CapturedAtUtc.LocalDateTime:HH:mm:ss}   {_selected.Value(point)}   {lead?.Name}";
    }

    private void LeaveGraph(object sender, MouseEventArgs e)
    {
        if (_shown.Length > 0) When.Text = $"{_shown[0].CapturedAtUtc.LocalDateTime:HH:mm:ss}   —   {_shown[_cursor].CapturedAtUtc.LocalDateTime:HH:mm:ss}";
    }

    private void CopyCommand(object sender, RoutedEventArgs e)
    {
        if (_report == null || _shown.Length == 0) return;
        try
        {
            var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "keeppc.exe"));
            var command = File.Exists(path) ? $"& '{path.Replace("'", "''")}'" : "keeppc";
            Clipboard.SetText($"{command} history --sample {_report.SampleKey(_shown[_cursor].Sequence)} --json");
            Foot.Text = "Команда скопирована";
        }
        catch (System.Runtime.InteropServices.COMException) { Foot.Text = "Буфер обмена занят. Повторите копирование."; }
    }

    internal long LastSequence => _report?.LastSequence ?? 0;

    internal void PreviewNetwork()
    {
        Select((_rows.FirstOrDefault(r => r.Metric.Send != null) ?? _rows.First()).Metric);
        Timeline.Value = _shown.Length / 2;
    }
}
