using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Bootstrap;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class ProcessesViewModel : ObservableObject
{
    private IReadOnlyList<ProcessLiveEntry> _entries = [];
    private IReadOnlyDictionary<int, WindowTarget[]> _titles = new Dictionary<int, WindowTarget[]>();
    private readonly ILogger<ProcessesViewModel>? _logger;
    private IReadOnlySet<int> _windows = new HashSet<int>();
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ProcessRow.Key> _added = [];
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

    internal IReadOnlyList<WindowTarget> WindowsFor(ProcessRow row) =>
        row.Instance != null && EntryFor(row) is { } entry && _titles.TryGetValue(entry.Pid, out var targets) ? targets : [];

    internal string? ActivateWindow(ProcessLiveEntry entry, WindowTarget target, bool maximize)
    {
        string? error = WindowOwners.Activate(entry, target, maximize);
        if (error != null)
            _logger?.LogWarning("Окно {Handle}, процесс {Pid}, запуск {Started}, развернуть {Maximize}: {Error}",
                target.Handle, entry.Pid, entry.StartedAtUtc, maximize, error);
        return error;
    }

    public ObservableCollection<ProcessRow> Rows { get; } = [];
    internal LaunchLabels Labels { get; set; } = new();
    internal void UpdateOrigins()
    {
        if (!Comparing && _entries.Count != 0) Refresh();
    }

    private string? Purpose(ProcessLiveEntry entry) => Labels.For(entry, _point?.SourceSessionId);
    public string Status { get; private set; } = "Ожидание замера…";
    public bool Paused => _pause.Paused;
    public string PauseLabel => _pause.Label;
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Refresh(); } }
    public bool Grouped { get => _grouped; set { if (SetProperty(ref _grouped, value)) { SaveSort(); Refresh(); } } }
    public ListSortDirection? NameDirection => Direction("Name");

    private ListSortDirection? Direction(string key) => key != _sort ? null :
        _descending ? ListSortDirection.Descending : ListSortDirection.Ascending;

    public void Display(IReadOnlyList<ProcessLiveEntry> entries, HistoryPoint point, IReadOnlySet<int> windows,
        IReadOnlyDictionary<int, ProcessDetail>? details = null, IReadOnlyDictionary<int, WindowTarget[]>? titles = null,
        bool missingActivity = false)
    {
        if (Paused) return;
        SetProperty(ref _missingActivity, missingActivity, nameof(ShowActivityNotice));
        _details = details ?? new Dictionary<int, ProcessDetail>();
        _point = point;
        Totals = ProcessTotals.From(point, entries);
        OnPropertyChanged(nameof(Totals));
        _entries = entries;
        _windows = windows;
        _values = new(point, entries, _details, windows);
        UpdateHeaders();
        _titles = titles ?? new Dictionary<int, WindowTarget[]>();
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
        _descending = key == _sort ? !_descending : key is "Cpu" or "Memory" or "Disk" or "Network" or "NetworkReceive" or "NetworkSend" or "Io" or "Gpu" or "Power" or "Trend" or "Handles";
        _sort = key;
        SetProperty(ref _grouped, key == "Name", nameof(Grouped));
        SaveSort();
        OnPropertyChanged(nameof(NameDirection));
        UpdateHeaders();
        Refresh();
    }

    private static string GroupName(ProcessLiveEntry entry) =>
        entry.Traffic?.IsRelay == true ? $"relay:{entry.Name}" : entry.Name;

    private bool ShowsNetwork => VisibleColumns.Any(c => c.Key is "Network" or "NetworkReceive" or "NetworkSend");
    public string? NetworkNotice => ShowsNetwork ? _point?.NetworkNotice : null;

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
        var filtered = query.Length == 0 ? _entries : _entries.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || p.Pid.ToString().Contains(query, StringComparison.Ordinal)
            || Purpose(p)?.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        List<ProcessRow> rows = new(filtered.Count);
        int found = filtered.Count;
        if (_selection.PinCount > 0 || PinnedOnly)
        {
            var pins = filtered.Where(_selection.Pinned).ToArray();
            if (Grouped && pins.Length > 0) rows.Add(new($"Закреплённые ({pins.Length})", null, null, null, null));
            rows.AddRange(Ordered(pins.Select(p => new[] { p })).Select(g => Row(g)));
            if (PinnedOnly) found = pins.Length;
            filtered = PinnedOnly ? [] : filtered.Where(p => !_selection.Pinned(p)).ToArray();
        }
        int afterPins = rows.Count;
        if (Grouped)
        {
            foreach (var section in filtered.GroupBy(GroupName, StringComparer.OrdinalIgnoreCase)
                .GroupBy(g => g.Any(p => _windows.Contains(p.Pid))).OrderByDescending(g => g.Key))
            {
                string title = section.Key ? "Приложения" : "Фоновые процессы";
                rows.Add(new($"{title} ({section.Count()})", null, null, null, null));
                var groups = section.Select(g => g.Count() == 1 ? g.ToArray() : g.OrderBy(p => p.Pid).ToArray());
                foreach (var group in Ordered(groups))
                {
                    rows.Add(Row(group));
                    if (group.Length > 1 && _expanded.Contains(GroupName(group[0])))
                        rows.AddRange(Ordered(group.Select(p => new[] { p })).Select(g => Row(g, child: true)));
                }
            }
        }
        else rows.AddRange(Ordered(filtered.Select(p => new[] { p })).Select(g => Row(g)));
        if (ShowsNetwork && !PinnedOnly) _values.InsertUnassigned(rows, afterPins, _sort, _descending, Grouped, query);
        double cpu = rows.Max(r => r.Cpu) ?? 0;
        double memory = rows.Max(r => r.Memory) ?? 0;
        double io = rows.Max(r => r.Io) ?? 0;
        var selection = SelectedRow?.Instance;
        FindMembershipChanges(rows);
        for (int i = 0; i < rows.Count; i++)
        {
            bool insert = i == Rows.Count || _added.Count != 0 && _added.Contains(rows[i].Identity);
            var previous = insert ? null : Rows[i];
            var next = rows[i].Present(previous, VisibleColumns, _values, cpu, memory, io);
            if (insert) Rows.Insert(i, next);
            else if (previous != next) Rows[i] = next;
        }
        if (selection.HasValue) SelectedRow = Rows.FirstOrDefault(r => r.Instance == selection);
        Status = PinnedOnly && _selection.PinCount == 0
            ? "Снимите фильтр и выберите «Закрепить» в меню строки"
            : $"{(Paused ? "Пауза   ·   " : "")}{_time}   ·   Найдено {found} из {_entries.Count}{_selection.Waiting}";
        OnPropertyChanged(nameof(Status));
    }

    private void FindMembershipChanges(List<ProcessRow> next)
    {
        _added.Clear();
        int first = 0;
        while (first < Rows.Count && first < next.Count && Rows[first].Identity == next[first].Identity) first++;
        if (first == Rows.Count) return;
        for (int i = first; i < next.Count; i++) _added.Add(next[i].Identity);
        for (int i = Rows.Count - 1; i >= first; i--)
            if (!_added.Remove(Rows[i].Identity)) Rows.RemoveAt(i);
    }

    private IEnumerable<ProcessLiveEntry[]> Ordered(IEnumerable<ProcessLiveEntry[]> groups)
    {
        if (_sort == "Name")
            return (_descending ? groups.OrderByDescending(g => g[0].Name) : groups.OrderBy(g => g[0].Name))
                .ThenBy(g => g[0].Pid);
        if (_sort == "Pid")
            return _descending ? groups.OrderByDescending(g => g[0].Pid) : groups.OrderBy(g => g[0].Pid);

        object? Key(ProcessLiveEntry[] g) => _sort switch
        {
            "Cpu" => Cpu(g),
            "Io" => Io(g),
            "Memory" => Memory(g),
            _ => _values.Extra(_sort, g)
        };
        var known = groups.Select(g => (Group: g, Value: Key(g))).OrderBy(x => x.Value == null);
        return (_descending ? known.ThenByDescending(x => x.Value) : known.ThenBy(x => x.Value))
            .ThenBy(x => x.Group[0].Pid).Select(x => x.Group);
    }

    private static double? Cpu(ProcessLiveEntry[] group) =>
        group.Length == 1 ? group[0].CpuRate :
        group.All(p => p.HasCpuRate == true) ? group.Sum(p => p.CpuPct) : null;

    private static double? Io(ProcessLiveEntry[] group) =>
        group.Length == 1 ? group[0].IoRate :
        group.All(p => p.IoRate.HasValue) ? group.Sum(p => p.IoRate) : null;

    private static double Memory(ProcessLiveEntry[] group) =>
        group.Length == 1 ? group[0].WorkingSetMb : group.Sum(p => p.WorkingSetMb);

    private ProcessRow Row(ProcessLiveEntry[] group, bool child = false)
    {
        var first = group[0];
        bool many = group.Length > 1;
        string? expand = many ? GroupName(first) : _titles.ContainsKey(first.Pid) ? $"window:{first.Pid}:{first.StartedAtUtc?.UtcTicks}" : null;
        bool expanded = expand != null && _expanded.Contains(expand);
        string? purpose = many ? null : Purpose(first);
        return new(many ? $"{first.Name} ({group.Length})" : first.Name, many ? null : first.Pid.ToString(),
            Cpu(group), Memory(group), Io(group),
            expand, expanded, child)
        {
            Windows = !many && expanded ? _titles[first.Pid] : [],
            Instance = many ? null : ProcessInstance.From(first),
            Pinned = !many && _selection.Pinned(first),
            Compared = !many && ProcessInstance.From(first) is { } key && _selection.Compared(key),
            StartedAtUtc = many ? null : first.StartedAtUtc,
            Purpose = purpose,
            Origin = many ? null : ProcessFamily.Origin(first, purpose),
            CanClose = !many && first.StartedAtUtc.HasValue && first.Pid != Environment.ProcessId && _windows.Contains(first.Pid),
            Members = group,
            Relay = first.Traffic?.IsRelay == true,
            Icon = many ? group.Select(p => Detail(p)?.Icon).FirstOrDefault(i => i != null) : Detail(first)?.Icon
        };
    }

    private readonly ProcessDetails _reader = new();
    private IReadOnlyDictionary<int, ProcessDetail> _details = new Dictionary<int, ProcessDetail>();
    private HistoryPoint? _point;
    private bool _reading;
    private ProcessValues _values = new(null, [], new Dictionary<int, ProcessDetail>(), new HashSet<int>());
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

    public ProcessesViewModel(ISettingsStore? settings = null, ILogger<ProcessesViewModel>? logger = null)
    {
        _logger = logger;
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
                titles ? WindowOwners.Read(entries) : new Dictionary<int, WindowTarget[]>()));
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
        OnPropertyChanged(nameof(NetworkNotice));
        OnPropertyChanged(nameof(TableWidth));
        OnPropertyChanged(nameof(DeviceSummary));
        if (_sort != "Name" && !VisibleColumns.Any(c => c.Key == _sort)) Sort("Name");
        else Refresh();
    }

    private void UpdateHeaders()
    {
        OnPropertyChanged(nameof(DeviceSummary));
        OnPropertyChanged(nameof(NetworkNotice));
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
                "NetworkReceive" => Metric.Speed(_point?.Devices.ExternalNetwork.ReceiveBps),
                "NetworkSend" => Metric.Speed(_point?.Devices.ExternalNetwork.SendBps),
                _ => null
            };
        }
    }

    private ProcessDetail? Detail(ProcessLiveEntry entry) => _details.GetValueOrDefault(entry.Pid);
}
