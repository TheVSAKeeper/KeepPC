using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Services.Platform;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed record ChartSeries(string BrushKey, IReadOnlyList<double?> Values,
    IReadOnlyList<double?> Secondary, double Maximum, int Cursor)
{
    internal Func<int, string>? Timestamp { get; init; }
    internal Func<int, string>? Label { get; init; }
    public string Reading(int index, int processor = -1)
    {
        if (index < 0 || index >= Values.Count) return "";
        if (processor >= 0 && processor < Processors.Count)
        {
            var line = Processors[processor];
            return $"{Timestamp?.Invoke(index)}   {line.Label}   {Metric.Number(line.Values[index])} %";
        }
        return $"{Timestamp?.Invoke(index)}   {Label?.Invoke(index)}";
    }
    public IReadOnlyList<ProcessorSeries> Processors { get; init; } = [];
}

public sealed record ProcessorSeries(int Group, int Number, double?[] Values)
{
    public string Label => Group == 0 ? $"ЦП {Number}" : $"ЦП {Group}:{Number}";
}

public sealed partial class ResourceRow : ObservableObject
{
    internal ResourceRow(Metric metric, string identity, ISettingsStore? store)
    {
        Identity = identity;
        Metric = metric;
        Fields = new(metric);
        _store = store;
        _prefix = "wpf.resource." + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(identity));
        _miniOverride = store?.GetInt(_prefix + ".mini", -1) switch { 0 => false, 1 => true, _ => null };
        _showValue = store?.GetBool(_prefix + ".value", true) ?? true;
        _showSubtitle = store?.GetBool(_prefix + ".subtitle", metric.Subtitle != null) ?? metric.Subtitle != null;
        _miniMode = FindMode(store?.GetStringValue(_prefix + ".mode"));
    }
    private readonly ISettingsStore? _store;
    private readonly string _prefix;
    private PlotMode _miniMode;
    [ObservableProperty] private bool? _miniOverride;
    [ObservableProperty] private bool _showValue;
    [ObservableProperty] private bool _showSubtitle;
    [ObservableProperty] private ChartSeries? _miniChart;
    public string? DeviceLabel => Metric.Subtitle ?? (Metric.Send != null ? Metric.Key[3..] : null);
    public string MiniKey => _miniMode.Key;
    internal string Identity { get; }
    partial void OnMiniOverrideChanged(bool? value) => _store?.SetInt(_prefix + ".mini", value == null ? -1 : value.Value ? 1 : 0);
    partial void OnShowValueChanged(bool value) => _store?.SetBool(_prefix + ".value", value);
    partial void OnShowSubtitleChanged(bool value) => _store?.SetBool(_prefix + ".subtitle", value);

    private PlotMode FindMode(string? key) => Fields.Modes.FirstOrDefault(m => !m.Split && m.Key == key)
        ?? Fields.Modes.First(m => m.Overview);

    internal void SetMiniMode(string key)
    {
        _miniMode = FindMode(key);
        _store?.SetValue(_prefix + ".mode", MiniKey);
    }

    internal string Reading(HistoryPoint point) => _miniMode.Overview ? Metric.Value(point) :
        $"{_miniMode.Title} · {_miniMode.Format(_miniMode.Read(point))}";

    internal ChartSeries Plot(HistoryPoint[] points, PlotMode mode, int cursor)
    {
        var values = points.Select(mode.Read).ToArray();
        return new(Metric.Send != null && mode.Read == Metric.Send ? "Chart.Send" : Metric.BrushKey,
            values, [], values.Max() is > 0 and double peak ? peak : 1, cursor)
        {
            Timestamp = i => points[i].CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss"),
            Label = i => $"{mode.Title}   {mode.Format(values[i])}"
        };
    }
    internal string MenuTitle => Metric.Send != null ? Metric.Key[3..] :
        Subtitle == null ? Title : $"{Title}   ·   {Subtitle}";
    internal ResourceFields Fields { get; }
    internal int ModeIndex { get; set; }
    internal PlotMode Mode => Fields.Modes[ModeIndex];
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
        Chart = new(Metric.BrushKey, values, sent, maximum, -1)
        {
            Timestamp = i => points[i].CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss"),
            Label = i => sent.Length == 0
                ? $"{Title}   {Metric.Value(points[i])}"
                : $"Приём {Metric.Speed(values[i])}   Отправка {Metric.Speed(sent[i])}"
        };
        MiniChart = _miniMode.Overview ? Chart : Plot(points, _miniMode, -1);
    }
}

public sealed record ResourceCard(string Title, string Value);

public sealed record Leader(string Name, int Pid, string Value);

public sealed partial class DashboardViewModel(IClipboardService clipboard, AgentCommand agent, ISettingsStore? settings = null) : ObservableObject
{
    private const string HiddenKey = "wpf.monitor.hiddenResources";
    private readonly HashSet<string> _hiddenResources = new(
        (settings?.GetStringValue(HiddenKey) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
    public IReadOnlyList<ResourceRow> Resources { get; private set; } = [];

    public void SetResource(ResourceRow resource, bool visible)
    {
        if (!Resources.Contains(resource) || Rows.Contains(resource) == visible || !visible && Rows.Count == 1) return;
        // Once the user edits the fallback list, keep its checked resource visible.
        if (Rows.Count == 1) _hiddenResources.Remove(Rows[0].Identity);
        if (visible) _hiddenResources.Remove(resource.Identity);
        else _hiddenResources.Add(resource.Identity);
        ApplyResources();
    }

    public void SetMiniMode(ResourceRow row, string key)
    {
        if (!Rows.Contains(row) || _shown.Length == 0) return;
        row.SetMiniMode(key);
        row.Update(_shown);
        UpdateDetail();
    }

    internal IEnumerable<PlotMode> MiniModes(ResourceRow row) =>
        row.Fields.Modes.Where(mode => !mode.Split && (Available(mode) || mode.Key == row.MiniKey));

    public void ShowAllResources()
    {
        _hiddenResources.Clear();
        ApplyResources();
    }

    private void ApplyResources()
    {
        settings?.SetValue(HiddenKey, string.Join(';', _hiddenResources.Order(StringComparer.Ordinal)));
        if (Resources.Count == 0) return;
        SelectVisibleResources();
        if (_shown.Length == 0) return;
        foreach (var row in Rows) row.Update(_shown);
        UpdateDetail();
    }

    private void SelectVisibleResources()
    {
        var previous = Selected;
        var visible = Resources.Where(row => !_hiddenResources.Contains(row.Identity)).ToArray();
        // Keep the monitor usable if the only visible adapter is unplugged.
        Rows = visible.Length == 0 ? [Resources[0]] : visible;
        _selected = Rows.FirstOrDefault(row => row.Identity == previous?.Identity) ?? Rows[0];
        if (_selected.Identity != previous?.Identity) _sort = _selected.Metric.Sort;
        OnPropertyChanged(nameof(Selected));
    }

    private readonly List<HistoryPoint> _points = [];
    private HistoryPoint[] _shown = [];
    private HistoryReport? _report;
    private int _seconds = 60;
    private int _sort;
    private int _cursor;
    private bool _paused;
    private readonly Dictionary<string, bool> _visibility = [];
    public string ModeLabel => Selected?.Mode.Title ?? "Общий";
    public IReadOnlyList<ResourceCard> Cards { get; private set; } = [];

    [RelayCommand]
    private void NextMode() => CycleMode(1);

    public void CycleMode(int direction)
    {
        if (!Ready || Selected == null || direction == 0) return;
        var modes = Selected.Fields.Modes;
        for (int step = 0; step < modes.Count; step++)
        {
            Selected.ModeIndex = (Selected.ModeIndex + Math.Sign(direction) + modes.Count) % modes.Count;
            if (Available(Selected.Mode)) break;
        }
        UpdateDetail();
    }

    private bool Available(PlotMode mode) => mode.Overview || (mode.Split
        ? _shown.Any(p => p.Cpu.Processors.Count > 0) : _shown.Any(p => mode.Read(p).HasValue));

    private string CardKey(ResourceField field) => $"wpf.cards.{Selected!.Metric.BrushKey[6..]}.{field.Key}";

    internal bool Visible(ResourceField field)
    {
        string key = CardKey(field);
        if (!_visibility.TryGetValue(key, out var shown))
            _visibility[key] = shown = settings == null ? field.DefaultVisible : settings.GetInt(key, field.DefaultVisible ? 1 : 0) == 1;
        return shown;
    }

    public void SetCard(string key, bool visible)
    {
        if (Selected?.Fields.Cards.FirstOrDefault(c => c.Key == key) is not { } field) return;
        string path = CardKey(field);
        _visibility[path] = visible;
        settings?.SetInt(path, visible ? 1 : 0);
        UpdateCards();
    }

    private void UpdateCards()
    {
        if (Selected == null || Point == null) return;
        var cards = Selected.Fields.Cards.Where(Visible).Select(c => new ResourceCard(c.Title, c.Value(Point) ?? "—")).ToArray();
        if (Cards.SequenceEqual(cards)) return;
        Cards = cards;
        OnPropertyChanged(nameof(Cards));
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
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _warnings = "";
    [ObservableProperty] private string _scale = "";
    [ObservableProperty] private string _time = "";

    internal HistoryReport? Report => _report;
    internal bool Disconnected => _error != null;
    public long LastSequence => _report?.LastSequence ?? 0;
    public string Heading => Selected?.Title ?? "Процессор";
    public string Current => Selected != null && Point != null ? Selected.Mode.Format(Selected.Mode.Read(Point)) : "—";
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
        Cards = [];
        _error = _feedback = null;
        _paused = false;
        Resources = [];
        Rows = [];
        Leaders = [];
        Chart = null;
        Description = Note = Warnings = Time = Scale = "";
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
        if (!Resources.Select(row => (row.Metric.Key, row.Subtitle)).SequenceEqual(metrics.Select(m => (m.Key, m.Subtitle))))
        {
            var occurrences = new Dictionary<string, int>();
            Resources = metrics.Select(metric =>
            {
                // A GPU LUID can change across boots. Distinguish duplicate models by occurrence.
                string key = metric.BrushKey == "Chart.Graphics" && metric.Subtitle != null
                    ? "gpu:" + metric.Subtitle : metric.Key;
                int ordinal = occurrences.GetValueOrDefault(key);
                occurrences[key] = ordinal + 1;
                string identity = $"{Uri.EscapeDataString(key)}:{ordinal}";
                var previous = Resources.FirstOrDefault(row => row.Identity == identity);
                return new ResourceRow(metric, identity, settings) { ModeIndex = previous?.ModeIndex ?? 0 };
            }).ToArray();
            SelectVisibleResources();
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
        _ => ProcessRate.Bytes((p.ReadKbPerSec + p.WriteKbPerSec) * 1024)
    };

    private void UpdateDetail()
    {
        if (!Ready || Selected?.Chart == null) return;
        var point = Point!;
        var metric = Selected.Metric;
        foreach (var row in Rows)
        {
            row.Value = row.Reading(point);
            if (row.MiniKey == "overview" && row.Metric.BrushKey == "Chart.Graphics" &&
                point.Devices.Graphics.FirstOrDefault(g => g.Id == row.Metric.Key)?.TemperatureC is double c)
                row.Value += $" · {c:0} °C";
        }
        if (!Available(Selected.Mode)) Selected.ModeIndex = Selected.Fields.Modes.FindIndex(m => m.Overview);
        var mode = Selected.Mode;
        if (mode.Split || mode.Overview)
        {
            var lines = mode.Split
                ? ReferenceEquals(Chart?.Values, Selected.Chart.Values) && Chart.Processors.Count > 0
                    ? Chart.Processors : ProcessorCharts()
                : [];
            Chart = Selected.Chart with { Cursor = Cursor, Processors = lines };
        }
        else
        {
            Chart = Selected.Plot(_shown, mode, Cursor);
        }
        OnPropertyChanged(nameof(ModeLabel));
        Scale = mode.Format(Chart.Maximum);
        Description = metric.Send != null ? metric.Key[3..] : metric.Subtitle ?? "";
        UpdateCards();
        Hover(null);
        Leaders = Ranked(point).Select(p => new Leader(p.Name, p.Pid, Amount(p))).ToArray();
        Warnings = string.Join(Environment.NewLine, point.Anomalies.Select(a => a.Summary));
        Note = Chart.Processors.Count > 0 ? "Наведите на график, чтобы увидеть номер ЦП и нагрузку. Нажмите для паузы." :
            metric.Send != null && mode.Overview ? "Сплошная линия показывает приём, пунктирная — отправку." :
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
            Time = Chart?.Reading(i, processor) ?? "";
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
