using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class ProcessesViewModel : ObservableObject
{
    private IReadOnlyList<ProcessLiveEntry> _entries = [];
    private IReadOnlyDictionary<int, string[]> _titles = new Dictionary<int, string[]>();
    private IReadOnlySet<int> _windows = new HashSet<int>();
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    public ProcessTotals Totals { get; private set; } = new("–", "–", "–", "–", "–");
    private string _sort = "Name";
    private bool _descending;
    private string _search = "";
    private bool _grouped = true;
    private readonly PauseState _pause = new();
    private string _time = "Ожидание замера…";

    private readonly ProcessSelection _selection;
    [ObservableProperty] private bool _pinnedOnly;
    [ObservableProperty] private bool _comparing;
    public ProcessComparison Comparison { get; }
    public ComparisonEditor Editor { get; }
    public int PinCount => _selection.PinCount;
    public string PinLabel => $"Только закреплённые ({_selection.PinCount})";
    public string CompareLabel => $"Сравнить ({_selection.LiveCount})";
    public bool CanCompare => _selection.LiveCount >= 2;
    public bool HasComparison => _selection.Count > 0;

    partial void OnPinnedOnlyChanged(bool value)
    {
        _settings?.SetBool("wpf.processes.pinnedOnly", value);
        Refresh();
    }

    partial void OnComparingChanged(bool value)
    {
        if (!value) Editor.CancelCommand.Execute(null);
        Refresh();
    }

    [RelayCommand]
    private void ClearComparison()
    {
        _selection.Clear();
        SelectionChanged();
    }

    [RelayCommand]
    private void Pin(ProcessRow row)
    {
        if (row.Instance is not { } key || !_entries.Any(p => ProcessInstance.From(p) == key)) return;
        _selection.TogglePin(key);
        SelectionChanged();
    }

    [RelayCommand]
    private void Mark(ProcessRow row)
    {
        if (row.Instance is not { } key || _entries.FirstOrDefault(p => ProcessInstance.From(p) == key) is not { } entry) return;
        _selection.ToggleComparison(key, entry.Name);
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(PinCount));
        OnPropertyChanged(nameof(PinLabel));
        OnPropertyChanged(nameof(CompareLabel));
        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(HasComparison));
        Refresh();
    }

    public bool Active { get; set; }
    public bool NeedsSample => Active && !Paused;
    private bool _missingActivity;
    private bool UsesActivity => VisibleColumns.Any(c => c.Key is "Power" or "Trend" or "Status");
    public bool ShowActivityNotice => _missingActivity && UsesActivity;
    [ObservableProperty] private ProcessRow? _selectedRow;

    internal ProcessLiveEntry? EntryFor(ProcessRow row) => int.TryParse(row.Pid, out int pid)
        ? _entries.FirstOrDefault(e => e.Pid == pid && e.StartedAtUtc == row.StartedAtUtc && e.Name == row.Name)
        : null;

    internal (ProcessLiveEntry Entry, DateTimeOffset Time, bool PreferOriginal)? SampleFor(ProcessRow row) =>
        _point is { } point && EntryFor(row) is { } entry ? (entry, point.CapturedAtUtc, Paused) : null;

    public ObservableCollection<ProcessRow> Rows { get; } = [];
    public string Status { get; private set; } = "Ожидание замера…";
    public bool Paused => _pause.Paused;
    public string PauseLabel => _pause.Label;
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Refresh(); } }
    public bool Grouped { get => _grouped; set { if (SetProperty(ref _grouped, value)) { SaveSort(); Refresh(); } } }
    public ListSortDirection? NameDirection => Direction("Name");

    private ListSortDirection? Direction(string key) => key != _sort ? null :
        _descending ? ListSortDirection.Descending : ListSortDirection.Ascending;

    public void Display(IReadOnlyList<ProcessLiveEntry> entries, HistoryPoint point, IReadOnlySet<int> windows,
        IReadOnlyDictionary<int, ProcessDetail>? details = null, IReadOnlyDictionary<int, string[]>? titles = null,
        bool missingActivity = false)
    {
        if (Paused) return;
        SetProperty(ref _missingActivity, missingActivity, nameof(ShowActivityNotice));
        _details = details ?? new Dictionary<int, ProcessDetail>();
        _point = point;
        Totals = ProcessTotals.From(point, entries);
        OnPropertyChanged(nameof(Totals));
        _entries = entries;
        UpdateHeaders();
        _windows = windows;
        _titles = titles ?? new Dictionary<int, string[]>();
        _time = point.CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss");
        var before = (_selection.PinCount, _selection.Count, _selection.LiveCount);
        _selection.Reconcile(entries);
        if (before != (_selection.PinCount, _selection.Count, _selection.LiveCount)) SelectionChanged();
        else Refresh();
    }

    public void Disconnect()
    {
        SetProperty(ref _missingActivity, false, nameof(ShowActivityNotice));
        _time = "Нет связи со сборщиком";
        Refresh();
    }

    [RelayCommand]
    private void Pause()
    {
        _pause.Toggle();
        RefreshPause();
    }

    internal void SetShiftPause(bool held)
    {
        if (!_pause.SetShift(held)) return;
        RefreshPause();
    }

    private void RefreshPause()
    {
        OnPropertyChanged(nameof(Paused));
        OnPropertyChanged(nameof(PauseLabel));
        Refresh();
    }

    [RelayCommand]
    private void Expand(string key)
    {
        if (!_expanded.Add(key)) _expanded.Remove(key);
        Refresh();
    }

    [RelayCommand]
    private void Sort(string key)
    {
        _descending = key == _sort ? !_descending : key is "Cpu" or "Memory" or "Disk" or "Network" or "Io" or "Gpu" or "Power" or "Trend" or "Handles";
        _sort = key;
        SetProperty(ref _grouped, key == "Name", nameof(Grouped));
        SaveSort();
        OnPropertyChanged(nameof(NameDirection));
        UpdateHeaders();
        Refresh();
    }

    private void Refresh()
    {
        if (Comparing)
        {
            Editor.Update(_entries);
            if (!CanCompare) Comparison.ShowWaiting(_selection.WaitingNames);
            if (_point != null) Comparison.Observe(_selection.Selected(_entries), _point, _details, Paused);
            Status = $"{(Paused ? "Пауза   ·   " : "")}{_time}   ·   Выбрано процессов: {_selection.LiveCount}{_selection.Waiting}";
            OnPropertyChanged(nameof(Status));
            return;
        }
        if (!CanCompare) Comparison.Reset();
        var query = Search.Trim();
        var filtered = _entries.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || p.Pid.ToString().Contains(query, StringComparison.Ordinal)).ToArray();
        List<ProcessRow> rows = [];
        int found = filtered.Length;
        if (_selection.PinCount > 0 || PinnedOnly)
        {
            var pins = filtered.Where(_selection.Pinned).ToArray();
            if (Grouped && pins.Length > 0) rows.Add(new($"Закреплённые ({pins.Length})", null, null, null, null));
            rows.AddRange(Ordered(pins.Select(p => new[] { p })).Select(Row));
            if (PinnedOnly) found = pins.Length;
            filtered = PinnedOnly ? [] : filtered.Where(p => !_selection.Pinned(p)).ToArray();
        }
        if (Grouped)
        {
            foreach (var section in filtered.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .GroupBy(g => g.Any(p => _windows.Contains(p.Pid))).OrderByDescending(g => g.Key))
            {
                string title = section.Key ? "Приложения" : "Фоновые процессы";
                rows.Add(new($"{title} ({section.Count()})", null, null, null, null));
                var groups = section.Select(g => g.OrderBy(p => p.Pid).ToArray()).ToArray();
                foreach (var group in Ordered(groups))
                {
                    rows.Add(Row(group));
                    if (group.Length > 1 && _expanded.Contains(group[0].Name))
                        rows.AddRange(Ordered(group.Select(p => new[] { p })).Select(g => Row(g) with { Child = true }));
                }
            }
        }
        else rows.AddRange(Ordered(filtered.Select(p => new[] { p })).Select(Row));
        double cpu = rows.Max(r => r.Cpu) ?? 0;
        double memory = rows.Max(r => r.Memory) ?? 0;
        double io = rows.Max(r => r.Io) ?? 0;
        var selection = SelectedRow?.Instance;
        // Keep the list and unchanged containers alive across sampling ticks.
        while (Rows.Count > rows.Count) Rows.RemoveAt(Rows.Count - 1);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            rows[i] = row with
            {
                CpuBar = cpu > 0 ? (row.Cpu ?? 0) / cpu : 0,
                MemoryBar = memory > 0 ? (row.Memory ?? 0) / memory : 0,
                IoBar = io > 0 ? (row.Io ?? 0) / io : 0
            };
            var next = rows[i];
            if (!next.Heading)
            {
                var cells = VisibleColumns.Select(c => Cell(c, next)).ToArray();
                next = next with { Cells = cells, Members = [] };
            }
            if (i == Rows.Count) Rows.Add(next);
            else if (Rows[i] with { Cells = next.Cells, Windows = next.Windows } != next || !Rows[i].Cells.SequenceEqual(next.Cells) || !Rows[i].Windows.SequenceEqual(next.Windows)) Rows[i] = next;
        }
        if (selection.HasValue) SelectedRow = Rows.FirstOrDefault(r => r.Instance == selection);
        Status = PinnedOnly && _selection.PinCount == 0
            ? "Снимите фильтр и выберите «Закрепить» в меню строки"
            : $"{(Paused ? "Пауза   ·   " : "")}{_time}   ·   Найдено {found} из {_entries.Count}{_selection.Waiting}";
        OnPropertyChanged(nameof(Status));
    }

    private IEnumerable<ProcessLiveEntry[]> Ordered(IEnumerable<ProcessLiveEntry[]> groups)
    {
        object? Key(ProcessLiveEntry[] g) => _sort switch
        {
            "Cpu" => Cpu(g),
            "Io" => Io(g),
            "Memory" => g.Sum(p => p.WorkingSetMb),
            "Pid" => g[0].Pid,
            "Name" => g[0].Name,
            _ => Extra(_sort, g)
        };
        var known = groups.OrderBy(g => Key(g) == null);
        return (_descending ? known.ThenByDescending(Key) : known.ThenBy(Key)).ThenBy(g => g[0].Pid);
    }

    private static double? Cpu(ProcessLiveEntry[] group) =>
        group.All(p => p.HasCpuRate == true) ? group.Sum(p => p.CpuPct) : null;

    private static double? Io(ProcessLiveEntry[] group) =>
        group.All(p => p.IoRate.HasValue) ? group.Sum(p => p.IoRate) : null;

    private ProcessRow Row(ProcessLiveEntry[] group)
    {
        var first = group[0];
        bool many = group.Length > 1;
        string? expand = many ? first.Name : _titles.ContainsKey(first.Pid) ? $"window:{first.Pid}:{first.StartedAtUtc?.UtcTicks}" : null;
        bool expanded = expand != null && _expanded.Contains(expand);
        return new(many ? $"{first.Name} ({group.Length})" : first.Name, many ? null : first.Pid.ToString(),
            Cpu(group), group.Sum(p => p.WorkingSetMb), Io(group),
            expand, expanded)
        {
            Windows = !many && expanded ? _titles[first.Pid] : [],
            Instance = many ? null : ProcessInstance.From(first),
            Pinned = !many && _selection.Pinned(first),
            Compared = !many && ProcessInstance.From(first) is { } key && _selection.Compared(key),
            StartedAtUtc = many ? null : first.StartedAtUtc,
            CanClose = !many && first.StartedAtUtc.HasValue && first.Pid != Environment.ProcessId && _windows.Contains(first.Pid),
            Members = group,
            Icon = group.Select(p => Detail(p)?.Icon).FirstOrDefault(i => i != null)
        };
    }

    private readonly ProcessDetails _reader = new();
    private IReadOnlyDictionary<int, ProcessDetail> _details = new Dictionary<int, ProcessDetail>();
    private HistoryPoint? _point;
    private bool _reading;
    private double _diskTotal;
    private double _networkTotal;
    private readonly ISettingsStore? _settings;
    private readonly ProcessColumn[] _defaults;
    public IReadOnlyList<ProcessColumn> Columns { get; private set; }
    public double TableWidth => NameWidth == 0 ? double.NaN : NameWidth + VisibleColumns.Sum(c => (double)c.Width) + 14;
    public int MinimumNameWidth => NameWidth == 0 ? 160 : NameWidth;
    private int _nameWidth;
    public int NameWidth
    {
        get => _nameWidth;
        set
        {
            if (!SetProperty(ref _nameWidth, value == 0 ? 0 : Math.Max(value, 100))) return;
            OnPropertyChanged(nameof(MinimumNameWidth));
            OnPropertyChanged(nameof(TableWidth));
            _settings?.SetInt("wpf.processes.nameWidth", _nameWidth);
        }
    }

    private void SaveSort()
    {
        _settings?.SetValue("wpf.processes.sort", _sort);
        _settings?.SetBool("wpf.processes.descending", _descending);
        _settings?.SetBool("wpf.processes.grouped", Grouped);
    }

    public void Move(ProcessColumn source, ProcessColumn target)
    {
        var order = Columns.ToList();
        int index = order.IndexOf(target);
        if (index < 0 || source == target || !order.Remove(source)) return;
        order.Insert(index, source);
        Columns = order;
        SaveOrder();
    }

    private void SaveOrder()
    {
        _settings?.SetValue("wpf.processes.order", string.Join(',', Columns.Select(c => c.Key)));
        ColumnsChanged();
    }

    public void ResetColumns()
    {
        Columns = _defaults;
        NameWidth = 0;
        foreach (var column in Columns)
        {
            column.Width = column.DefaultWidth;
            column.Visible = column.DefaultVisible;
            column.Percent = false;
        }
        SaveOrder();
    }
    public IReadOnlyList<ProcessColumn> VisibleColumns { get; private set; }

    public ProcessesViewModel(ISettingsStore? settings = null)
    {
        _settings = settings;
        Comparison = new(settings);
        _selection = new(settings);
        Editor = new(_selection, SelectionChanged);
        _pinnedOnly = settings?.GetBool("wpf.processes.pinnedOnly", false) == true;
        _nameWidth = settings?.GetInt("wpf.processes.nameWidth", 0) is >= 100 and var width ? width : 0;
        _defaults = ProcessColumn.Create(settings, ColumnsChanged);
        foreach (var column in _defaults)
            column.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ProcessColumn.Width)) OnPropertyChanged(nameof(TableWidth));
            };
        var order = settings?.GetStringValue("wpf.processes.order")?.Split(',') ?? [];
        Columns = _defaults.OrderBy(c => Array.IndexOf(order, c.Key) is >= 0 and var i ? i : int.MaxValue).ToArray();
        if (settings?.GetStringValue("wpf.processes.sort") is string key &&
            (key == "Name" || Columns.Any(c => c.Visible && c.Key == key)))
        {
            _sort = key;
            _descending = settings.GetBool("wpf.processes.descending", false);
            _grouped = settings.GetBool("wpf.processes.grouped", key == "Name");
        }
        VisibleColumns = Columns.Where(c => c.Visible).ToArray();
        UpdateHeaders();
    }

    internal async Task DisplayLiveAsync(IReadOnlyList<ProcessLiveEntry> entries, HistoryPoint point,
        IReadOnlyDictionary<int, ProcessActivity>? activity)
    {
        if (_reading || !NeedsSample) return;
        _reading = true;
        try
        {
            bool commands = !Comparing && VisibleColumns.Any(c => c.Key == "Command");
            bool accounting = !Comparing && UsesActivity;
            bool titles = !Comparing;
            var (details, windows) = await Task.Run(() => (_reader.Read(entries, commands, accounting ? activity : null),
                titles ? WindowOwners.Read(entries) : new Dictionary<int, string[]>()));
            if (NeedsSample) Display(entries, point, windows.Keys.ToHashSet(), details, windows, missingActivity: activity == null);
        }
        finally { _reading = false; }
    }

    public string DeviceSummary => (VisibleColumns.Any(c => c.Key == "Disk"), VisibleColumns.Any(c => c.Key == "Network")) switch
    {
        (true, true) => "",
        (false, true) => $"Диск {Totals.Disk}",
        (true, false) => $"Сеть {Totals.Network}",
        _ => Totals.Devices
    };

    private void ColumnsChanged()
    {
        VisibleColumns = Columns.Where(c => c.Visible).ToArray();
        OnPropertyChanged(nameof(VisibleColumns));
        OnPropertyChanged(nameof(ShowActivityNotice));
        OnPropertyChanged(nameof(TableWidth));
        OnPropertyChanged(nameof(DeviceSummary));
        if (_sort != "Name" && !VisibleColumns.Any(c => c.Key == _sort)) Sort("Name");
        else Refresh();
    }

    private void UpdateHeaders()
    {
        OnPropertyChanged(nameof(DeviceSummary));
        _diskTotal = _entries.Sum(e => e.DiskBytesPerSec ?? 0);
        _networkTotal = _entries.Sum(e => e.NetworkBitsPerSec ?? 0);
        foreach (var column in Columns)
        {
            column.Direction = Direction(column.Key);
            column.Total = column.Key switch
            {
                "Handles" => ProcessLiveEntry.CountHandles(_entries)?.ToString("N0") ?? "–",
                "Cpu" => Totals.Cpu,
                "Memory" => Totals.Memory,
                "Io" => Totals.Io,
                "Gpu" => _point?.Devices.Graphics.Max(g => g.BusyPct) is double busy ? $"{busy:0.0}%" : "–",
                "Disk" => Totals.Disk,
                "Network" => Totals.Network,
                _ => null
            };
        }
    }

    private ProcessDetail? Detail(ProcessLiveEntry entry) => _details.GetValueOrDefault(entry.Pid);

    private object? Extra(string key, IReadOnlyList<ProcessLiveEntry> group)
    {
        var first = group[0];
        var info = Detail(first);
        double? Sum(Func<ProcessLiveEntry, double?> select)
        {
            double total = 0;
            foreach (var entry in group)
            {
                if (select(entry) is not double amount) return null;
                total += amount;
            }
            return total;
        }
        return key switch
        {
            "Handles" => ProcessLiveEntry.CountHandles(group),
            "Type" => group.Any(p => _windows.Contains(p.Pid)) ? "Приложение" : "Фоновый процесс",
            "Status" => group.All(p => Detail(p)?.Suspended == true) ? "Приостановлен" :
                group.Any(p => Detail(p)?.Suspended == false) ? "Работает" : null,
            "Publisher" => group.All(p => Detail(p)?.Publisher == info?.Publisher) ? info?.Publisher : null,
            "Command" => group.Count == 1 ? info?.Command : null,
            "Image" => info?.ImageName ?? first.Name,
            "Isolation" => group.All(p => Detail(p)?.Isolation == info?.Isolation) ? info?.Isolation : null,
            "Disk" => Sum(e => e.DiskBytesPerSec),
            "Network" => Sum(e => e.NetworkBitsPerSec),
            "Power" => Sum(e => Detail(e)?.Power),
            "Trend" => Sum(e => Detail(e)?.Trend),
            "Gpu" => group.Max(p => p.Gpu?.Busy),
            "Engine" => group.MaxBy(p => p.Gpu?.Busy)?.Gpu?.Engine,
            _ => null
        };
    }

    private ProcessCell Cell(ProcessColumn column, ProcessRow row)
    {
        static string Percent(double? value, double total) => value.HasValue && total > 0 ? $"{100 * value / total:0.0}%" : "–";
        var extra = Extra(column.Key, row.Members);
        var number = extra as double?;
        string? text = column.Key switch
        {
            "Pid" => row.Pid,
            "Cpu" => row.CpuText,
            "Memory" => column.Percent ? Percent(row.Memory, (_point?.Memory.TotalGb ?? 0) * 1024) : $"{row.Memory:N1}",
            "Io" => ProcessRate.Bytes(row.Io * 1024),
            "Disk" => column.Percent ? Percent(number, _diskTotal) : ProcessRate.Bytes(number),
            "Network" => column.Percent ? Percent(number, _networkTotal) : Metric.Speed(number),
            "Gpu" when number != null => $"{number:0.0}%",
            "Power" or "Trend" when number != null => $"{number:N1} Мтакт/с",
            _ => extra?.ToString()
        };
        var bar = column.Key switch { "Cpu" => row.CpuBar, "Memory" => row.MemoryBar, "Io" => row.IoBar, _ => 0 };
        return new(column, text ?? "–", bar, column.Key);
    }
}
