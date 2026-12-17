using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed record ComparisonValue(string Text, string Difference, bool Highest, double Share);
public sealed record ComparisonStats(bool Baseline, ChartSeries Chart, string Average, string Peak,
    string Change, string Above, string Coverage, IReadOnlyList<ComparisonValue> Values);

public sealed partial class ComparisonColumn(string name, int pid) : ObservableObject
{
    public string Name { get; } = name;
    public int Pid { get; } = pid;
    [ObservableProperty] private ComparisonStats _stats = null!;
}

public sealed partial class ProcessComparison : ObservableObject
{
    private sealed record Frame(long Sequence, DateTimeOffset Time, double?[][] Values);
    private sealed record Measure(string Title, string Brush, Func<ProcessLiveEntry, double?> Read,
        Func<double, string> Format, bool Percent = false)
    {
        public string Text(double? value) => value.HasValue ? Format(value.Value) : "—";

        public string Difference(double? delta)
        {
            if (delta is not double number) return "—";
            if (number == 0) return "=";
            var magnitude = Math.Abs(number);
            string amount = Percent ? $"{magnitude:0.##} п. п." : Format(magnitude);
            return (number > 0 ? "+" : "−") + amount;
        }
    }

    private static string Memory(double n) => $"{n:N1} МБ";
    private static string Rate(double n) => ProcessRate.Bytes(n);
    private static string Percent(double n) => $"{n:0.##} %";
    private static readonly Measure[] Measures =
    [
        new("ЦП", "Chart.Cpu", e => e.HasCpuRate == true ? e.CpuPct : null, Percent, true),
        new("ОЗУ", "Chart.Memory", e => e.WorkingSetMb, Memory),
        new("Чтение", "Chart.Disk", e => e.HasReadRate == true ? e.ReadKbPerSec * 1024 : null, Rate),
        new("Запись", "Chart.Disk", e => e.HasWriteRate == true ? e.WriteKbPerSec * 1024 : null, Rate),
        new("GPU", "Chart.Graphics", e => e.Gpu?.Busy, Percent, true),
        new("Дескрипторы", "Chart.Receive", e => e.Handles, n => n.ToString("N0")),
        new("Потоки", "Chart.Receive", e => e.Threads, n => n.ToString("N0")),
        new("Частная память", "Chart.Memory", e => e.PrivateMemoryMb, Memory)
    ];

    private readonly List<Frame> _frames = [];
    private ProcessInstance[] _keys = [];
    private readonly ISettingsStore? _store;
    private int _metric;
    private int _baseline;
    public IReadOnlyList<string> Metrics { get; } = Measures.Select(m => m.Title).ToArray();
    [ObservableProperty] private IReadOnlyList<ComparisonColumn> _columns = [];
    [ObservableProperty] private string _window = "";
    [ObservableProperty] private string _scale = "";

    internal ProcessComparison(ISettingsStore? store)
    {
        _store = store;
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
    }

    internal void Observe(ProcessLiveEntry[] entries, HistoryPoint point)
    {
        if (entries.Length < 2) { Reset(); return; }
        if (_frames.Count > 0 && (point.Sequence < _frames[^1].Sequence || point.CapturedAtUtc < _frames[^1].Time))
            Reset();
        if (entries.Length != _keys.Length || entries.Where((e, i) => ProcessInstance.From(e) != _keys[i]).Any())
        {
            Reset();
            _keys = entries.Select(e => ProcessInstance.From(e)!.Value).ToArray();
            Columns = entries.Select(e => new ComparisonColumn(e.Name, e.Pid)).ToArray();
            var saved = _store?.GetStringValue("wpf.processes.baseline");
            _baseline = Math.Max(0, Array.FindIndex(_keys, key => $"{key.Pid}:{key.Started}" == saved));
        }
        if (_frames.Count > 0 && point.Sequence == _frames[^1].Sequence) _frames.RemoveAt(_frames.Count - 1);
        _frames.RemoveAll(f => point.CapturedAtUtc - f.Time > TimeSpan.FromMinutes(1));
        _frames.Add(new(point.Sequence, point.CapturedAtUtc, Measures.Select(m => entries.Select(m.Read).ToArray()).ToArray()));
        Render();
    }

    private void Render()
    {
        if (_frames.Count == 0) return;
        var last = _frames[^1];
        var metric = Measures[_metric];
        var slots = new List<Frame?>();
        foreach (var frame in _frames)
        {
            if (slots.LastOrDefault() is { } previous && frame.Sequence > previous.Sequence + 1) slots.Add(null);
            slots.Add(frame);
        }
        var maximum = _frames.Max(f => f.Values[_metric].Max());
        Scale = metric.Text(maximum);
        Window = $"{_frames[0].Time.LocalDateTime:HH:mm:ss} – {last.Time.LocalDateTime:HH:mm:ss}   ·   Замеров: {_frames.Count}";
        var rows = _keys.Select(_ => new List<ComparisonValue>()).ToArray();
        for (int i = 0; i < Measures.Length; i++)
        {
            var values = last.Values[i];
            var high = values.Max();
            bool distinct = high > values.Min();
            for (int j = 0; j < values.Length; j++)
            {
                var value = values[j];
                rows[j].Add(new(Measures[i].Text(value), j == _baseline ? "" : Measures[i].Difference(value - values[_baseline]),
                    distinct && high == value, high > 0 ? (value / high) ?? 0 : 0));
            }
        }
        for (int index = 0; index < Columns.Count; index++)
        {
            var samples = slots.Select(f => f?.Values[_metric][index]).ToArray();
            var plot = new ChartSeries(metric.Brush, samples, [], maximum > 0 ? maximum.Value : 1, -1)
            {
                Timestamp = i => slots[i]?.Time.LocalDateTime.ToString("HH:mm:ss") ?? "Пропуск",
                Label = i => metric.Text(samples[i])
            };
            var peak = samples.Max();
            string coverage = $"Измерено {samples.Count(n => n.HasValue)} из {_frames.Count}";
            if (peak.HasValue) coverage += $" · Пик в {plot.Timestamp(Array.IndexOf(samples, peak))}";
            int paired = 0, above = 0;
            foreach (var frame in _frames)
            {
                var values = frame.Values[_metric];
                if (values[index] is not double observed || values[_baseline] is not double reference) continue;
                paired++;
                if (observed > reference) above++;
            }
            string frequency = index == _baseline ? "База" : paired == 0 ? "—" : $"{above} из {paired}";
            Columns[index].Stats = new(index == _baseline, plot, metric.Text(samples.Average()),
                metric.Text(peak), samples.Length > 1 ? metric.Difference(samples[^1] - samples[0]) : "—", frequency, coverage, rows[index]);
        }
    }
}
