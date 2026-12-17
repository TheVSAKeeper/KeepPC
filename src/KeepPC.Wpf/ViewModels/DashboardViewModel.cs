using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Services.Platform;

namespace KeepPC.Wpf.ViewModels;

public sealed record ChartSeries(string BrushKey, IReadOnlyList<double?> Values,
    IReadOnlyList<double?> Secondary, double Maximum, int Cursor)
{
    public IReadOnlyList<ProcessorSeries> Processors { get; init; } = [];
}

public sealed record ProcessorSeries(int Group, int Number, double?[] Values)
{
    public string Label => Group == 0 ? $"ЦП {Number}" : $"ЦП {Group}:{Number}";
}

public sealed partial class ResourceRow : ObservableObject
{
    internal ResourceRow(Metric metric) => Metric = metric;
    internal Metric Metric { get; }
    public string Title => Metric.Title;
    public string? Subtitle => Metric.Subtitle;
    [ObservableProperty] private string _value = "—";
    [ObservableProperty] private ChartSeries? _chart;

    internal void Update(HistoryPoint[] points)
    {
        var values = points.Select(Metric.Read).ToArray();
        var sent = Metric.Send == null ? [] : points.Select(Metric.Send).ToArray();
        double maximum = sent.Length == 0 ? 100 : Math.Max(1, Math.Max(values.Max() ?? 0, sent.Max() ?? 0));
        Chart = new(Metric.BrushKey, values, sent, maximum, -1);
    }
}

public sealed record Leader(string Name, int Pid, string Value);

public sealed partial class DashboardViewModel(IClipboardService clipboard, AgentCommand agent) : ObservableObject
{
    private readonly List<HistoryPoint> _points = [];
    private HistoryPoint[] _shown = [];
    private HistoryReport? _report;
    private int _seconds = 60;
    private int _sort;
    private int _cursor;
    private bool _paused;
    private bool _split = true;
    public bool CanSplit => Selected?.Metric.Key == "cpu" && _shown.Any(p => p.Cpu.Processors.Count > 0);
    public string ModeLabel => _split ? "Общий" : "По ЦП";

    [RelayCommand]
    private void ToggleProcessors()
    {
        if (!CanSplit) return;
        _split = !_split;
        UpdateDetail();
    }

    private ProcessorSeries[] ProcessorCharts()
    {
        var series = new Dictionary<(int, int), ProcessorSeries>();
        for (int i = 0; i < _shown.Length; i++)
        {
            foreach (var cpu in _shown[i].Cpu.Processors)
            {
                var key = (cpu.Group, cpu.Number);
                if (!series.TryGetValue(key, out var line))
                    series[key] = line = new(cpu.Group, cpu.Number, new double?[_shown.Length]);
                line.Values[i] = cpu.BusyPct;
            }
        }
        return series.Values.OrderBy(line => line.Group).ThenBy(line => line.Number).ToArray();
    }
    private bool _hidden;
    private string? _error;
    private string? _feedback;
    private ResourceRow? _selected;

    [ObservableProperty] private IReadOnlyList<ResourceRow> _rows = [];
    [ObservableProperty] private IReadOnlyList<Leader> _leaders = [];
    [ObservableProperty] private ChartSeries? _chart;
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _warnings = "";
    [ObservableProperty] private string _scale = "";
    [ObservableProperty] private string _time = "";

    internal HistoryReport? Report => _report;
    internal bool Disconnected => _error != null;
    public long LastSequence => _report?.LastSequence ?? 0;
    public string Heading => Selected?.Title ?? "Процессор";
    public string Current => Selected?.Value ?? "—";
    public int LastIndex => Math.Max(0, _shown.Length - 1);
    public bool Ready => Point != null && _error == null;
    public bool Paused => _paused;
    public string PauseLabel => Paused ? "Продолжить" : "Пауза";
    public string RangeLabel => _seconds == 60 ? "60 с" : $"{_seconds / 60} мин";
    public string SortLabel => _sort switch { 0 => "По ЦП", 1 => "По памяти", _ => "По вводу-выводу" };
    public string Status => _error != null ? "Нет связи" : !Ready ? "Подключение…" :
        Paused ? $"Пауза   {Point!.CapturedAtUtc.LocalDateTime:HH:mm:ss}" : $"Сейчас   {Point!.CapturedAtUtc.LocalDateTime:HH:mm:ss}";
    public string Footer => _error ?? (!Ready ? "Ожидание первого замера" :
        !CanCopy ? "Замер вышел за пределы истории" : _feedback ??
        $"Шаг {_report!.Period.TotalSeconds:0.#} с   ·   История {_report.Retention.TotalMinutes:0.#} мин   ·   {Point!.ProcessCount} процессов");
    public bool CanCopy => Ready && _report?.OldestAvailableUtc <= Point?.CapturedAtUtc;
    private HistoryPoint? Point => _shown.Length == 0 ? null : _shown[_cursor];

    public ResourceRow? Selected
    {
        get => _selected;
        set
        {
            if (value == null || !Rows.Contains(value) || !SetProperty(ref _selected, value)) return;
            _sort = value.Metric.Sort;
            UpdateDetail();
        }
    }

    public int Cursor
    {
        get => _cursor;
        set
        {
            if (value != _cursor) Seek(value);
        }
    }

    public void Seek(int index)
    {
        if (!Ready || index < 0 || index > LastIndex) return;
        _paused = true;
        _cursor = index;
        _feedback = null;
        UpdateDetail();
    }

    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (!hidden && !Paused) Refresh();
    }

    public void Reset()
    {
        _points.Clear();
        _shown = [];
        _report = null;
        _selected = null;
        _cursor = _sort = 0;
        _seconds = 60;
        _split = true;
        _error = _feedback = null;
        _paused = false;
        Rows = [];
        Leaders = [];
        Chart = null;
        Description = Details = Note = Warnings = Time = Scale = "";
        OnPropertyChanged(string.Empty);
    }

    public void ShowError(string message)
    {
        _error = message;
        OnPropertyChanged(string.Empty);
    }

    public void Display(HistoryReport report)
    {
        if (_report != null && _report.SessionId != report.SessionId) Reset();
        _report = report;
        long last = _points.Count == 0 ? 0 : _points[^1].Sequence;
        _points.AddRange(report.Samples.Where(p => p.Sequence > last));
        while (_points.Count > 0 && _points[0].CapturedAtUtc < report.OldestAvailableUtc) _points.RemoveAt(0);
        if (report.Samples.Count > 0) _error = null;
        OnPropertyChanged(nameof(Report));
        if (_hidden || _paused)
        {
            NotifyStatus();
            return;
        }
        Refresh();
    }

    private void Refresh()
    {
        if (_points.Count == 0 || _error != null) return;
        var latest = _points[^1];
        var metrics = Metric.Available(latest).ToArray();
        if (!Rows.Select(row => (row.Metric.Key, row.Subtitle)).SequenceEqual(metrics.Select(m => (m.Key, m.Subtitle))))
        {
            string? previous = Selected?.Metric.Key;
            Rows = metrics.Select(m => new ResourceRow(m)).ToArray();
            _selected = Rows.FirstOrDefault(r => r.Metric.Key == previous) ?? Rows[0];
            OnPropertyChanged(nameof(Selected));
        }
        _shown = _points.Where(p => (latest.CapturedAtUtc - p.CapturedAtUtc).TotalSeconds <= _seconds).ToArray();
        _cursor = LastIndex;
        _feedback = null;
        foreach (var row in Rows) row.Update(_shown);
        OnPropertyChanged(nameof(LastIndex));
        UpdateDetail();
    }

    private IReadOnlyList<ProcessLiveEntry> Ranked(HistoryPoint p) =>
        _sort switch { 0 => p.TopCpu, 1 => p.TopMemory, _ => p.TopIo };

    private string Amount(ProcessLiveEntry p) => _sort switch
    {
        0 => $"{p.CpuPct:0.#} %",
        1 => $"{p.PrivateMemoryMb:N0} МБ",
        _ => $"{(p.ReadKbPerSec + p.WriteKbPerSec) / 1024:0.##} МБ/с"
    };

    private void UpdateDetail()
    {
        if (!Ready || Selected?.Chart == null) return;
        var point = Point!;
        var metric = Selected.Metric;
        foreach (var row in Rows)
        {
            row.Value = row.Metric.Value(point);
            if (row.Metric.BrushKey == "Chart.Graphics" &&
                point.Devices.Graphics.FirstOrDefault(g => g.Id == row.Metric.Key)?.TemperatureC is double c)
                row.Value += $" · {c:0} °C";
        }
        var lines = _split && CanSplit
            ? ReferenceEquals(Chart?.Values, Selected.Chart.Values) && Chart.Processors.Count > 0
                ? Chart.Processors : ProcessorCharts()
            : [];
        Chart = Selected.Chart with { Cursor = Cursor, Processors = lines };
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(ModeLabel));
        Scale = metric.Send == null ? "100 %" : Metric.Speed(Chart.Maximum);
        Description = metric.Describe(point);
        Details = metric.Detail(point);
        Hover(null);
        Leaders = Ranked(point).Select(p => new Leader(p.Name, p.Pid, Amount(p))).ToArray();
        Warnings = string.Join(Environment.NewLine, point.Anomalies.Select(a => a.Summary));
        Note = Chart.Processors.Count > 0 ? "Наведите на график, чтобы увидеть номер ЦП и нагрузку. Нажмите для паузы." :
            metric.Send != null ? "Сплошная линия показывает приём, пунктирная — отправку." :
            _sort == 2 ? "Ввод-вывод процессов включает операции с кешем и другими устройствами." :
            point.Anomalies.Count > 0 ? $"Предупреждения: {point.Anomalies.Count}. Наведите для подробностей." :
            "Выберите точку на графике для просмотра процессов.";
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(SortLabel));
        OnPropertyChanged(nameof(RangeLabel));
        OnPropertyChanged(nameof(Cursor));
        NotifyStatus();
    }

    private void NotifyStatus()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Footer));
        OnPropertyChanged(nameof(Paused));
        OnPropertyChanged(nameof(PauseLabel));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(Ready));
    }

    public void Hover(int? index, int processor = -1)
    {
        if (!Ready || Selected == null) return;
        if (index is int i && i >= 0 && i < _shown.Length)
        {
            var p = _shown[i];
            if (processor >= 0 && Chart != null && processor < Chart.Processors.Count)
            {
                var line = Chart.Processors[processor];
                Time = $"{p.CapturedAtUtc.LocalDateTime:HH:mm:ss}   {line.Label}   {Metric.Number(line.Values[i])} %";
                return;
            }
            Time = $"{p.CapturedAtUtc.LocalDateTime:HH:mm:ss}   {Selected.Metric.Value(p)}   {Ranked(p).FirstOrDefault()?.Name}";
        }
        else Time = $"{_shown[0].CapturedAtUtc.LocalDateTime:HH:mm:ss}   —   {_shown[^1].CapturedAtUtc.LocalDateTime:HH:mm:ss}";
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (!Ready) return;
        _paused = !_paused;
        if (Paused) NotifyStatus(); else Refresh();
    }

    [RelayCommand]
    private void ToggleRange()
    {
        if (!Ready) return;
        int[] ranges = [60, 300, 900, 1800, 3600];
        _seconds = ranges.FirstOrDefault(range => range > _seconds && range <= _report!.Retention.TotalSeconds, 60);
        _paused = false;
        Refresh();
    }

    [RelayCommand]
    private void ChangeSort()
    {
        _sort = (_sort + 1) % 3;
        UpdateDetail();
    }

    [RelayCommand]
    private void Copy()
    {
        if (!CanCopy) return;
        _feedback = clipboard.TrySetText(agent.ForSample(_report!.SampleKey(Point!.Sequence)))
            ? "Команда скопирована" : "Буфер обмена занят. Повторите копирование.";
        OnPropertyChanged(nameof(Footer));
    }
}
