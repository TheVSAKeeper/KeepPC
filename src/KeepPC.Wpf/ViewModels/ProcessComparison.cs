using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Bootstrap;
using System.Windows.Media;

namespace KeepPC.Wpf.ViewModels;

public sealed record ComparisonValue(string Text, string Difference, bool Highest, double Share, string Display, string Hint);
public sealed record ComparisonStats(bool Baseline, string Heading, ChartSeries Chart, string Average, string Peak,
    string Change, string Above, string Coverage, IReadOnlyList<ComparisonValue> Values);

public sealed partial class ComparisonColumn(string name, int pid) : ObservableObject
{
    public string Name { get; } = name;
    public int Pid { get; } = pid;
    public string Label => $"{Name}  ·  PID {Pid}";
    internal (ProcessLiveEntry Entry, DateTimeOffset Time, bool PreferOriginal) Sample { get; set; }
    [ObservableProperty] private ImageSource? _icon;
    [ObservableProperty] private ComparisonStats _stats = null!;
}

public sealed partial class ProcessComparison : ObservableObject
{
    private sealed record Frame(long Sequence, DateTimeOffset Time, MemorySummary Memory, double?[][] Values);
    private sealed record Measure(string Key, string Title, string Brush, Func<ProcessLiveEntry, double?> Read,
        Func<double, string> Format, bool Percent = false)
    {
        public string Text(double? value) => value.HasValue ? Format(value.Value) : "–";

        public string Difference(double? delta)
        {
            if (delta is not double number) return "–";
            if (number == 0) return "=";
            var magnitude = Math.Abs(number);
            string amount = Percent ? $"{magnitude:0.0} п. п." : Format(magnitude);
            return (number > 0 ? "+" : "−") + amount;
        }
    }

    private static string Memory(double n) => $"{n:N1} МБ";
    private static string Rate(double n) => ProcessRate.Bytes(n);
    private static string Percent(double n) => $"{n:0.0} %";
    private static string Speed(double n) => Metric.Speed(n);
    private static readonly Measure[] Measures =
    [
        new("cpu", "ЦП", Themes.ChartPalette.Cpu, e => e.HasCpuRate == true ? e.CpuPct : null, Percent, true),
        new("memory", "ОЗУ", Themes.ChartPalette.Memory, e => e.WorkingSetMb, Memory),
        new("read", "Чтение", Themes.ChartPalette.Disk, e => e.HasReadRate == true ? e.ReadKbPerSec * 1024 : null, Rate),
        new("write", "Запись", Themes.ChartPalette.Disk, e => e.HasWriteRate == true ? e.WriteKbPerSec * 1024 : null, Rate),
        new("gpu", "GPU", Themes.ChartPalette.Graphics, e => e.Gpu?.Busy, Percent, true),
        new("handles", "Дескрипторы", Themes.ChartPalette.Receive, e => e.Handles, n => n.ToString("N0")),
        new("threads", "Потоки", Themes.ChartPalette.Receive, e => e.Threads, n => n.ToString("N0")),
        new("private", "Частная память", Themes.ChartPalette.Memory, e => e.PrivateMemoryMb, Memory),
        new("network", "Сеть", Themes.ChartPalette.Receive, e => e.NetworkBitsPerSec, Speed),
        new("networkReceive", "Приём", Themes.ChartPalette.Receive, e => e.Traffic?.ReceiveBitsPerSec, Speed),
        new("networkSend", "Отправка", Themes.ChartPalette.Send, e => e.Traffic?.SendBitsPerSec, Speed)
    ];

    private readonly List<Frame> _frames = [];
    private ProcessInstance[] _keys = [];
    private readonly ISettingsStore? _store;
    private int _metric;
    private int _baseline;
    public ComparisonOptions Options { get; }
    public string Explanation => Options.Differences
        ? "Разница = значение процесса минус значение выбранного."
        : "По умолчанию сравниваем с первым отмеченным процессом.";
    [ObservableProperty] private string _emptyTitle = "Выберите хотя бы два процесса";
    [ObservableProperty] private string _emptyHint = "";
    internal void ShowWaiting(string names)
    {
        EmptyTitle = names.Length == 0 ? "Выберите хотя бы два процесса" : "Выбор сохранён";
        EmptyHint = names.Length == 0
            ? "В списке процессов удерживайте Ctrl и нажимайте на строки. Затем нажмите «Сравнить»."
            : $"Ожидаются процессы: {names}. В составе сравнения можно заменить или убрать любую строку.";
    }

    public bool Ready => Columns.Count >= 2;
    public ComparisonColumn? Reference
    {
        get => Ready ? Columns[_baseline] : null;
        set
        {
            if (value != null && value != Reference && Columns.Contains(value)) UseBaseline(value.Pid);
        }
    }
    [ObservableProperty] private IReadOnlyList<string> _visibleMetrics = [];
    [ObservableProperty] private bool _settingsOpen;
    [RelayCommand]
    private void CloseSettings() => SettingsOpen = false;

    [RelayCommand]
    private void ToggleSettings() => SettingsOpen = !SettingsOpen;

    partial void OnColumnsChanged(IReadOnlyList<ComparisonColumn> value)
    {
        OnPropertyChanged(nameof(Ready));
        OnPropertyChanged(nameof(Reference));
    }
    [ObservableProperty] private IReadOnlyList<ComparisonColumn> _columns = [];
    [ObservableProperty] private string _window = "";
    [ObservableProperty] private string? _networkNotice;
    private string? _networkLimitation;
    [ObservableProperty] private string _scale = "";

    internal ProcessComparison(ISettingsStore? store)
    {
        _store = store;
        ShowWaiting("");
        Options = new(store, Measures.Select(m => (m.Key, m.Title)).ToArray(), Render);
        Options.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Options.Differences)) OnPropertyChanged(nameof(Explanation));
        };
        _metric = Math.Max(0, Array.FindIndex(Measures, m => m.Title == store?.GetStringValue("wpf.processes.metric")));
    }

    public int MetricIndex
    {
        get => _metric;
        set
        {
            if (value < 0 || value >= Measures.Length || !SetProperty(ref _metric, value)) return;
            _store?.SetValue("wpf.processes.metric", Measures[value].Title);
            Render();
        }
    }

    [RelayCommand]
    private void UseBaseline(int pid)
    {
        int index = Array.FindIndex(_keys, key => key.Pid == pid);
        if (index < 0) return;
        _baseline = index;
        OnPropertyChanged(nameof(Reference));
        _store?.SetValue("wpf.processes.baseline", $"{pid}:{_keys[index].Started}");
        Render();
    }

    internal void Reset()
    {
        if (_frames.Count == 0) return;
        _frames.Clear();
        _keys = [];
        Columns = [];
        Window = Scale = "";
        NetworkNotice = _networkLimitation = null;
    }

    internal void Observe(ProcessLiveEntry[] entries, HistoryPoint point, IReadOnlyDictionary<int, ProcessDetail> details, bool paused)
    {
        if (entries.Length < 2) { Reset(); return; }
        if (_frames.Count > 0 && (point.Sequence < _frames[^1].Sequence || point.CapturedAtUtc < _frames[^1].Time))
            Reset();
        if (entries.Length != _keys.Length || entries.Where((e, i) => ProcessInstance.From(e) != _keys[i]).Any())
        {
            Reset();
            _keys = entries.Select(e => ProcessInstance.From(e)!.Value).ToArray();
            var saved = _store?.GetStringValue("wpf.processes.baseline");
            _baseline = Math.Max(0, Array.FindIndex(_keys, key => $"{key.Pid}:{key.Started}" == saved));
            Columns = entries.Select(e => new ComparisonColumn(e.Name, e.Pid)).ToArray();
        }
        for (int i = 0; i < Columns.Count; i++)
        {
            var column = Columns[i];
            column.Sample = (entries[i], point.CapturedAtUtc, paused);
            if (details.GetValueOrDefault(column.Pid)?.Icon is { } icon) column.Icon = icon;
        }
        if (_frames.Count > 0 && point.Sequence == _frames[^1].Sequence) _frames.RemoveAt(_frames.Count - 1);
        _frames.RemoveAll(f => point.CapturedAtUtc - f.Time > TimeSpan.FromMinutes(1));
        _networkLimitation = point.NetworkNotice;
        _frames.Add(new(point.Sequence, point.CapturedAtUtc, point.Memory, Measures.Select(m => entries.Select(m.Read).ToArray()).ToArray()));
        Render();
    }

    private void Render()
    {
        if (_frames.Count == 0) return;
        var last = _frames[^1];
        var metric = Measures[_metric];
        NetworkNotice = Options.ShowTrend && Options.Rows[_metric].Network || Options.Rows.Any(r => r.Visible && r.Network)
            ? _networkLimitation : null;
        var frames = _frames.Where(f => last.Time - f.Time <= TimeSpan.FromSeconds(Options.Seconds)).ToArray();
        var visible = Options.Rows.Where(row => row.Visible).Select(row => row.Title).ToArray();
        if (!VisibleMetrics.SequenceEqual(visible)) VisibleMetrics = visible;
        var slots = new List<Frame?>();
        foreach (var frame in frames)
        {
            if (slots.LastOrDefault() is { } previous && frame.Sequence > previous.Sequence + 1) slots.Add(null);
            slots.Add(frame);
        }
        var highest = frames.Max(f => f.Values[_metric].Max());
        double? limit = metric.Key switch
        {
            "memory" => last.Memory.TotalGb * 1024,
            "private" => last.Memory.CommitTotalGb * 1024,
            _ => metric.Percent ? 100 : null
        };
        var maximum = ChartSeries.UpperBound(highest, limit);
        Scale = highest.HasValue ? $"до {metric.Text(maximum)}" : "Нет данных";
        Window = $"{frames[0].Time.LocalDateTime:HH:mm:ss} – {last.Time.LocalDateTime:HH:mm:ss}   ·   Замеров: {frames.Length}";
        var rows = _keys.Select(_ => new List<ComparisonValue>()).ToArray();
        for (int i = 0; i < Measures.Length; i++)
        {
            if (!Options.Rows[i].Visible) continue;
            var values = last.Values[i];
            var high = values.Max();
            bool distinct = high > values.Min();
            for (int j = 0; j < values.Length; j++)
            {
                var value = values[j];
                string text = Measures[i].Text(value);
                string delta = j == _baseline ? "" : Measures[i].Difference(value - values[_baseline]);
                string display = Options.Differences && j != _baseline ? delta : text;
                string hint = j == _baseline ? $"{text} · Отсчёт от этого процесса" :
                    $"{text} · Разница с {Columns[_baseline].Label}: {delta}";
                rows[j].Add(new(text, delta, Options.Highlight && distinct && high == value,
                    Options.Bars && !Options.Differences && high > 0 ? (value / high) ?? 0 : 0, display, hint));
            }
        }
        for (int index = 0; index < Columns.Count; index++)
        {
            var samples = slots.Select(f => f?.Values[_metric][index]).ToArray();
            var plot = new ChartSeries(metric.Brush, samples, [], maximum, -1)
            {
                Limit = limit,
                Timestamp = i => slots[i]?.Time.LocalDateTime.ToString("HH:mm:ss") ?? "Пропуск",
                Label = i => metric.Text(samples[i])
            };
            var peak = samples.Max();
            string coverage = $"Измерено {samples.Count(n => n.HasValue)} из {frames.Length}";
            if (peak.HasValue) coverage += $" · Пик в {plot.Timestamp(Array.IndexOf(samples, peak))}";
            int paired = 0, above = 0;
            foreach (var frame in frames)
            {
                var values = frame.Values[_metric];
                if (values[index] is not double observed || values[_baseline] is not double reference) continue;
                paired++;
                if (observed > reference) above++;
            }
            string frequency = index == _baseline ? "–" : paired == 0 ? "–" : $"{above} из {paired}";
            string heading = index == _baseline ? "Выбранный" : Options.Differences ? "Разница" : "Сейчас";
            Columns[index].Stats = new(index == _baseline, heading, plot, metric.Text(samples.Average()),
                metric.Text(peak), samples.Length > 1 ? metric.Difference(samples[^1] - samples[0]) : "–", frequency, coverage, rows[index]);
        }
    }
}
