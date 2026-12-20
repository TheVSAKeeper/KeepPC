using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Services.Platform;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed record ResourceCard(string Title, string Value, bool Primary = false, bool Compact = false,
    string? ShortTitle = null, string? DisplayValue = null, bool Descriptive = false)
{
    public string Caption => ShortTitle ?? Title;
    private string Reading => DisplayValue ?? Value;
    public string Prefix => Reading.StartsWith("≈ ", StringComparison.Ordinal) ? "≈ " : "";
    public string Unit { get; } = UnitOf(DisplayValue ?? Value);
    private static string UnitOf(string value) => value.LastIndexOf(' ') is > 0 and var split &&
        value[(split + 1)..] is "%" or "МГц" or "об/мин" or "ГГц" or "ГБ" or "МБ" or "КБ" or "°C" or "мс" or "оп/с"
            or "Б/с" or "КБ/с" or "МБ/с" or "ГБ/с" or "ТБ/с" or "бит/с" or "кбит/с" or "Мбит/с" or "Гбит/с"
        ? value[split..] : "";
    public string Amount => Reading[Prefix.Length..^Unit.Length];
}

public sealed record Leader(ProcessLiveEntry Entry, string Value, NetworkReading? Reading = null)
{
    public string Name => Entry.Name;
    public int Pid => Entry.Pid;
    public string Hint => Reading == null ? "Свойства процесса" : $"{Reading.Hint}\nОткрыть свойства процесса";
}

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
        _selected = Rows.FirstOrDefault(row => row.Identity == (previous?.Identity ?? settings?.GetStringValue("wpf.monitor.resource"))) ?? Rows[0];
        OnPropertyChanged(nameof(Selected));
    }

    private readonly List<HistoryPoint> _points = [];
    private HistoryPoint[] _shown = [];
    private HistoryReport? _report;
    private int _seconds = settings?.GetInt("wpf.monitor.range", 60) is (0 or 300 or 900 or 1800 or 3600) and var range ? range : 60;
    private int _cursor;
    private readonly PauseState _pause = new();
    private readonly Dictionary<string, bool> _visibility = [];
    public IReadOnlyList<GraphicsPlot> GraphicsPlots { get; private set; } = [];
    public bool MultiGraph => GraphicsPlots.Count > 0;
    public string ModeLabel => MultiGraph ? "Обзор" : Selected?.Mode.Title ?? "Общий";
    private readonly RankingRows<DashboardCard> _cards = [];
    public IReadOnlyList<DashboardCard> Cards => _cards;

    [RelayCommand]
    private void NextMode() => CycleMode(1);

    public void CycleResource(int direction)
    {
        if (!Ready || Rows.Count < 2 || direction == 0) return;
        int index = 0;
        while (index < Rows.Count && Rows[index] != Selected) index++;
        Selected = Rows[(index + Math.Sign(direction) + Rows.Count) % Rows.Count];
    }

    public void CycleMode(int direction)
    {
        if (!Ready || Selected == null || direction == 0) return;
        var modes = Selected.Fields.Modes;
        for (int step = 0; step < modes.Count; step++)
        {
            Selected.ModeIndex = (Selected.ModeIndex + Math.Sign(direction) + modes.Count) % modes.Count;
            if (Available(Selected.Mode)) break;
        }
        Selected.SavePlot();
        UpdateDetail();
    }

    private bool Available(PlotMode mode) => mode.Overview || (mode.Split
        ? _shown.Any(p => p.Cpu.Processors.Count > 0) : _shown.Any(p => mode.Read(p).HasValue));

    private string CardKey(ResourceField field) => $"wpf.cards.{Selected!.Metric.CardGroup}.{field.Key}";

    internal bool Visible(ResourceField field)
    {
        string key = CardKey(field);
        if (!_visibility.TryGetValue(key, out var shown))
            _visibility[key] = shown = settings == null ? field.DefaultVisible : settings.GetInt(key, field.DefaultVisible ? 1 : 0) == 1;
        return shown;
    }

    internal void SetCard(ResourceField field, bool visible)
    {
        if (Selected == null || !Selected.Fields.Cards.Exists(c => ReferenceEquals(c, field))) return;
        string path = CardKey(field);
        _visibility[path] = visible;
        settings?.SetInt(path, visible ? 1 : 0);
        UpdateCards();
    }

    private void UpdateCards()
    {
        if (Selected == null || Point == null) return;
        var mode = Selected.Mode;
        string key = mode.Overview || mode.Split ? Selected.Fields.Cards[0].Key : mode.Key;
        _cards.Update(Selected.Fields.Cards.Where(c => Visible(c) || c.Key == key && !mode.Overview && !mode.Split)
            .Where(c => c.Key != "temperature" || Selected.Metric.Kind == ResourceKind.Graphics ||
                Selected.HasTemperature)
            .OrderByDescending(c => c.Key == key)
            .Select((c, i) =>
            {
                var reading = c.Card(Point, c.Key == key ? Current : null);
                return i < _cards.Count ? _cards[i].Update(reading) : new DashboardCard(reading);
            }));
    }

    private bool _hidden;
    private string? _error;
    private string? _feedback;
    private ResourceRow? _selected;

    [ObservableProperty] private IReadOnlyList<ResourceRow> _rows = [];
    private readonly RankingRows<Leader> _leaders = [];
    public IReadOnlyList<Leader> Leaders => _leaders;
    [ObservableProperty] private NetworkBreakdown? _network;
    [ObservableProperty] private ChartSeries? _chart;
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _sampleHint = "";
    [ObservableProperty] private string _scale = "";
    [ObservableProperty] private string _time = "";

    internal HistoryReport? Report => _report;
    internal bool Disconnected => _error != null;
    public long LastSequence => _report?.LastSequence ?? 0;
    public string Heading => Selected?.Title ?? "Процессор";
    public string Current => Selected != null && Point != null ? Selected.Mode.Format(Selected.Mode.Read(Point)) : "–";
    public int LastIndex => Math.Max(0, _shown.Length - 1);
    public bool Ready => Point != null && _error == null;
    public bool Paused => _pause.Paused;
    public string PauseLabel => _pause.Label;
    public string RangeLabel => _seconds switch { 0 => "Весь сеанс", 60 => "60 с", _ => $"{_seconds / 60} мин" };
    public string LeaderTitle => Selected?.Metric.Kind == ResourceKind.Network ? "Приложения" : "Процессы ПК";
    public string LeaderLabel => Selected?.Metric.Kind switch
    {
        ResourceKind.Disk => "Все диски",
        ResourceKind.Network => $"Все подключения · {LeaderTime?.LocalDateTime:HH:mm:ss}",
        ResourceKind.Graphics => Selected.Title,
        ResourceKind.Memory => "Частная память",
        _ => "ЦП"
    };
    public string Status => _error != null ? "Нет связи" : !Ready ? "Подключение…" :
        Paused ? $"Пауза   {Point!.CapturedAtUtc.LocalDateTime:HH:mm:ss}" : $"Сейчас   {Point!.CapturedAtUtc.LocalDateTime:HH:mm:ss}";
    public string Footer => _error ?? (!Ready ? "Ожидание первого замера" :
        !CanCopy ? "Замер вышел за пределы истории" : _feedback ??
        $"Шаг {_report!.Period.TotalSeconds:0.#} с   ·   История {(_report.WholeSession ? "за сеанс" : $"{_report.Retention.TotalMinutes:0.#} мин")}   ·   {Point!.ProcessCount} процессов");
    public bool CanCopy => Ready && _report!.Contains(Point!);
    internal ProcessWindow? ProcessSample => Point is { } point && _report != null
        ? new(point.SourceSessionId ?? _report.SessionId, point.Sequence, point.Sequence) : null;
    internal ProcessMetric ProcessMeasure => Selected?.Metric.Kind switch
    {
        ResourceKind.Graphics => ProcessMetric.Gpu,
        ResourceKind.Memory => ProcessMetric.Private,
        ResourceKind.Disk => ProcessMetric.Disk,
        ResourceKind.Network => ProcessMetric.Network,
        _ => ProcessMetric.Cpu
    };
    private HistoryPoint? Point => _shown.Length == 0 ? null : _shown[_cursor];

    public ResourceRow? Selected
    {
        get => _selected;
        set
        {
            if (value == null || !Rows.Contains(value) || !SetProperty(ref _selected, value)) return;
            settings?.SetValue("wpf.monitor.resource", value.Identity);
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
        _pause.Freeze();
        _cursor = index;
        _feedback = null;
        UpdateDetail();
    }

    internal void SetShiftPause(bool held)
    {
        if (!_pause.SetShift(held)) return;
        if (!Paused && !_hidden && _points.Count > 0 && _error == null) Refresh();
        else NotifyStatus();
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
        _cursor = 0;
        _cards.Clear();
        _error = _feedback = null;
        _pause.ClearManualPause();
        Resources = [];
        Rows = [];
        _leaders.Clear();
        Network = null;
        _heldMetric = null;
        LeaderTime = null;
        Chart = null;
        GraphicsPlots = [];
        Description = SampleHint = Time = Scale = "";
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
        if (_seconds == 0 && !report.WholeSession) _seconds = 60;
        long last = _points.Count == 0 ? 0 : _points[^1].Sequence;
        _points.AddRange(report.Samples.Where(p => p.Sequence > last));
        while (_points.Count > 0 && !report.Contains(_points[0])) _points.RemoveAt(0);
        if (report.Samples.Count > 0) _error = null;
        if (_points.Count == 0) NotifyStatus();
        OnPropertyChanged(nameof(Report));
        if (_hidden || Paused)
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
                string key = metric.Kind == ResourceKind.Graphics && metric.Subtitle != null
                    ? "gpu:" + metric.Subtitle : metric.Key;
                int ordinal = occurrences.GetValueOrDefault(key);
                occurrences[key] = ordinal + 1;
                string identity = $"{Uri.EscapeDataString(key)}:{ordinal}";
                var previous = Resources.FirstOrDefault(row => row.Identity == identity);
                return previous == null ? new ResourceRow(metric, identity, settings) : new ResourceRow(metric, identity, settings) { ModeIndex = previous.ModeIndex };
            }).ToArray();
            SelectVisibleResources();
        }
        int first = _points.Count - 1;
        if (_seconds == 0) first = 0;
        else while (first > 0 && (latest.SessionElapsed - _points[first - 1].SessionElapsed ??
            latest.CapturedAtUtc - _points[first - 1].CapturedAtUtc).TotalSeconds <= _seconds) first--;
        _shown = new HistoryPoint[_points.Count - first];
        _points.CopyTo(first, _shown, 0, _shown.Length);
        _cursor = LastIndex;
        _feedback = null;
        foreach (var row in Rows) row.Update(_shown);
        OnPropertyChanged(nameof(LastIndex));
        UpdateDetail();
    }

    [ObservableProperty] private string _emptyLeaders = "";

    private int _leaderCount = 3;
    private Metric? _heldMetric;
    internal DateTimeOffset? LeaderTime { get; private set; }

    internal void HoldLeaders(bool hold)
    {
        _heldMetric = hold && (Leaders.Count > 0 || Network?.HasDetails == true) ? Selected?.Metric : null;
        if (!hold && Point != null && Selected != null) UpdateLeaders(Point, Selected.Metric);
    }

    internal void SetLeaderCount(int count)
    {
        _leaderCount = count;
        _heldMetric = null;
        if (Point != null && Selected != null) UpdateLeaders(Point, Selected.Metric);
    }

    private void UpdateLeaders(HistoryPoint point, Metric metric)
    {
        if (ReferenceEquals(_heldMetric, metric)) return;
        _heldMetric = null;
        LeaderTime = point.CapturedAtUtc;
        OnPropertyChanged(nameof(LeaderLabel));
        IReadOnlyList<ProcessLiveEntry> entries = metric.Kind switch
        {
            ResourceKind.Memory => point.TopMemory,
            ResourceKind.Disk => point.TopDisk,
            ResourceKind.Network => point.TopNetwork.Where(p => p.Traffic?.IsRelay != true).ToArray(),
            ResourceKind.Graphics => point.TopGraphics.GetValueOrDefault(metric.Key) ?? [],
            _ => point.TopCpu
        };
        if (entries.Count > _leaderCount) entries = entries.Take(_leaderCount).ToArray();
        var scale = metric.Kind == ResourceKind.Network ? NetworkBreakdown.Scale(point) : default;
        _leaders.Update(metric.Kind switch
        {
            ResourceKind.Memory => entries.Where(p => p.PrivateMemoryMb > 0).Select(p => new Leader(p, $"{p.PrivateMemoryMb:N1} МБ")),
            ResourceKind.Disk => entries.Where(p => p.DiskBytesPerSec > 0).Select(p => new Leader(p, ProcessRate.Bytes(p.DiskBytesPerSec))),
            ResourceKind.Network => entries.Where(p => p.NetworkBitsPerSec > 0).Select(p => new Leader(p, Metric.Speed(p.NetworkBitsPerSec),
                new(p.Name, p.Pid, p.NetworkBitsPerSec, p.Traffic, scale.Divisor))),
            ResourceKind.Graphics => entries.Where(p => p.Gpu?.Adapters.GetValueOrDefault(metric.Key) > 0)
                .Select(p => new Leader(p, $"{Metric.Number(p.Gpu!.Adapters[metric.Key])} %")),
            _ => entries.Where(p => p.CpuPct > 0).Select(p => new Leader(p, $"{p.CpuPct:0.0} %"))
        });
        if (metric.Kind != ResourceKind.Network) Network = null;
        else if (Network == null) Network = new(point, Leaders, scale);
        else Network.Update(point, scale);
        EmptyLeaders = entries.Count > 0 ? "Нет активности" :
            Network?.HasDetails == true ? "Нет данных о приложениях" : "Нет данных за этот замер";
    }

    internal void SetGraphics(PlotMode plot, bool visible)
    {
        if (Selected == null || !Selected.SetGraphics(plot, visible)) return;
        Selected.ModeIndex = Selected.Fields.Modes.FindIndex(m => m.Overview);
        Selected.SavePlot();
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        if (!Ready || Selected?.Chart == null) return;
        var point = Point!;
        var metric = Selected.Metric;
        foreach (var row in Rows)
        {
            row.Value = row.Reading(point);
            if (row.MiniKey == "overview" && row.Metric.Kind == ResourceKind.Graphics &&
                point.Devices.Graphics.FirstOrDefault(g => g.Id == row.Metric.Key)?.TemperatureC is double c)
                row.Value += $" · {c:0.0} °C";
        }
        if (!Available(Selected.Mode)) Selected.ModeIndex = Selected.Fields.Modes.FindIndex(m => m.Overview);
        var mode = Selected.Mode;
        if (mode.Split || mode.Overview)
        {
            var lines = mode.Split
                ? ReferenceEquals(Chart?.Values, Selected.Chart.Values) && Chart.Processors.Count > 0
                    ? Chart.Processors : ChartValues.Processors(_shown, Chart)
                : [];
            Chart = Selected.Chart with { Cursor = Cursor, Processors = lines };
        }
        else
        {
            Chart = Selected.Plot(_shown, mode, Cursor, Chart);
        }
        var plots = mode.Overview ? Selected.GraphicsPlots : [];
        if (!ReferenceEquals(plots, GraphicsPlots))
        {
            GraphicsPlots = plots;
            OnPropertyChanged(nameof(GraphicsPlots));
            OnPropertyChanged(nameof(MultiGraph));
        }
        OnPropertyChanged(nameof(ModeLabel));
        foreach (var plot in plots) plot.Update(Selected, _shown, Cursor);
        Scale = MultiGraph ? "" : (Chart.Limit == null ? "Авто · " : "") + mode.Format(Chart.Maximum);
        Description = metric.AdapterName ?? metric.Subtitle ?? "";
        UpdateCards();
        Hover(null);
        UpdateLeaders(point, metric);
        var hint = Chart.Processors.Count > 0 ? "Наведите на график, чтобы увидеть номер ЦП и нагрузку. Нажмите для паузы." :
            metric.Send != null && mode.Overview ? "Сплошная линия показывает приём, пунктирная – отправку." :
            "Выберите точку на графике для просмотра процессов.";
        SampleHint = point.Anomalies.Count == 0 ? hint :
            $"{hint}\n\nПредупреждения: {point.Anomalies.Count}\n" +
            string.Join("\n", point.Anomalies.Select(a => $"• {a.Summary}"));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(LeaderTitle));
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

    public void Hover(int? index, int processor = -1, ChartSeries? source = null)
    {
        if (!Ready || Selected == null) return;
        if (index is int i && i >= 0 && i < _shown.Length)
        {
            Time = (source ?? Chart)?.Reading(i, processor) ?? "";
        }
        else Time = $"{_shown[0].CapturedAtUtc.LocalDateTime:HH:mm:ss}   –   {_shown[^1].CapturedAtUtc.LocalDateTime:HH:mm:ss}";
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (!Ready) return;
        _pause.Toggle();
        if (Paused) NotifyStatus(); else Refresh();
    }

    [RelayCommand]
    private void ToggleRange()
    {
        if (!Ready) return;
        int[] ranges = [60, 300, 900, 1800, 3600];
        _seconds = ranges.FirstOrDefault(range => range > _seconds && (_report!.WholeSession ||
            range <= _report.Retention.TotalSeconds), _report!.WholeSession ? 0 : 60);
        settings?.SetInt("wpf.monitor.range", _seconds);
        _pause.ClearManualPause();
        if (!Paused) Refresh(); else NotifyStatus();
    }

    [RelayCommand]
    private void Copy()
    {
        if (!CanCopy) return;
        var command = agent.ForSample(_report!.SampleKey(Point!));
        _feedback = command == null ? "Не найден CLI этой установки KeepPC" : clipboard.TrySetText(command)
            ? "Команда скопирована" : "Буфер обмена занят. Повторите копирование.";
        OnPropertyChanged(nameof(Footer));
    }
}
