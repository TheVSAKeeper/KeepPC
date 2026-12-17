using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;
using System.Windows.Media;

namespace KeepPC.Wpf.ViewModels;

public sealed record ProcessRow(string Name, string? Pid, double? Cpu, double? Memory, double? Io,
    string? Group = null, string? Arrow = null, bool Child = false)
{
    public double CpuBar { get; init; }
    public double MemoryBar { get; init; }
    public double IoBar { get; init; }
    public bool Heading => Memory == null;
    public string? CpuText => Heading ? null : Cpu is null ? "—" : $"{Cpu:0.#} %";
    public ImageSource? Icon { get; init; }
    public IReadOnlyList<ProcessCell> Cells { get; init; } = [];
    public IReadOnlyList<ProcessLiveEntry> Members { get; init; } = [];
}

public sealed partial class ProcessesViewModel : ObservableObject, IPageHeader
{
    public string PageTitle => "Процессы";
    public string? PageDescription => null;

    private IReadOnlyList<ProcessLiveEntry> _entries = [];
    private IReadOnlySet<int> _windows = new HashSet<int>();
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    public ProcessTotals Totals { get; private set; } = new("—", "—", "—", "—", "—");
    private string _sort = "Name";
    private bool _descending;
    private string _search = "";
    private bool _grouped = true;
    private bool _paused;
    private string _time = "Ожидание замера…";

    public bool Active { get; set; }
    public bool NeedsSample => Active && !_paused;
    public ObservableCollection<ProcessRow> Rows { get; } = [];
    public string Status { get; private set; } = "Ожидание замера…";
    public string PauseLabel => _paused ? "Продолжить" : "Пауза";
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) Refresh(); } }
    public bool Grouped { get => _grouped; set { if (SetProperty(ref _grouped, value)) Refresh(); } }
    public string? NameArrow => Arrow("Name");

    private string? Arrow(string key) => key != _sort ? null : _descending ? "⌄" : "⌃";

    public void Display(IReadOnlyList<ProcessLiveEntry> entries, HistoryPoint point, IReadOnlySet<int> windows,
        IReadOnlyDictionary<int, ProcessDetail>? details = null)
    {
        if (_paused) return;
        _details = details ?? new Dictionary<int, ProcessDetail>();
        _point = point;
        Totals = ProcessTotals.From(point, entries);
        OnPropertyChanged(nameof(Totals));
        _entries = entries;
        UpdateHeaders();
        _windows = windows;
        _time = point.CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss");
        Refresh();
    }

    public void Disconnect()
    {
        _time = "Нет связи со сборщиком";
        Refresh();
    }

    [RelayCommand]
    private void Pause()
    {
        _paused = !_paused;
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
        _descending = key == _sort ? !_descending : key is "Cpu" or "Memory" or "Disk" or "Network" or "Io" or "Gpu" or "Power" or "Trend";
        _sort = key;
        SetProperty(ref _grouped, key == "Name", nameof(Grouped));
        OnPropertyChanged(nameof(NameArrow));
        UpdateHeaders();
        Refresh();
    }

    private void Refresh()
    {
        var query = Search.Trim();
        var filtered = _entries.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || p.Pid.ToString().Contains(query, StringComparison.Ordinal)).ToArray();
        List<ProcessRow> rows = [];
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
            else if (Rows[i] with { Cells = next.Cells } != next || !Rows[i].Cells.SequenceEqual(next.Cells)) Rows[i] = next;
        }
        Status = $"{(_paused ? "Пауза   ·   " : "")}{_time}   ·   Найдено {filtered.Length} из {_entries.Count}";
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
        group.All(p => p.HasReadRate == true && p.HasWriteRate == true)
            ? group.Sum(p => p.ReadKbPerSec + p.WriteKbPerSec) : null;

    private ProcessRow Row(ProcessLiveEntry[] group)
    {
        var first = group[0];
        bool many = group.Length > 1;
        return new(many ? $"{first.Name} ({group.Length})" : first.Name, many ? null : first.Pid.ToString(),
            Cpu(group), group.Sum(p => p.WorkingSetMb), Io(group),
            many ? first.Name : null, many ? _expanded.Contains(first.Name) ? "⌄" : "›" : null)
        { Members = group, Icon = group.Select(p => Detail(p)?.Icon).FirstOrDefault(i => i != null) };
    }

    private readonly ProcessDetails _reader = new();
    private IReadOnlyDictionary<int, ProcessDetail> _details = new Dictionary<int, ProcessDetail>();
    private HistoryPoint? _point;
    private bool _reading;
    private double _diskTotal;
    private double _networkTotal;
    public IReadOnlyList<ProcessColumn> Columns { get; }
    public IReadOnlyList<ProcessColumn> VisibleColumns { get; private set; }

    public ProcessesViewModel(ISettingsStore? settings = null)
    {
        Columns = ProcessColumn.Create(settings, ColumnsChanged);
        VisibleColumns = Columns.Where(c => c.Visible).ToArray();
    }

    internal async Task DisplayLiveAsync(IReadOnlyList<ProcessLiveEntry> entries, HistoryPoint point)
    {
        if (_reading || !NeedsSample) return;
        _reading = true;
        try
        {
            bool commands = VisibleColumns.Any(c => c.Key == "Command");
            bool accounting = VisibleColumns.Any(c => c.Key is "Disk" or "Network" or "Power" or "Trend" or "Status");
            var details = await Task.Run(() => _reader.Read(entries, commands, accounting));
            if (NeedsSample) Display(entries, point, WindowOwners.Read(), details);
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
        OnPropertyChanged(nameof(DeviceSummary));
        if (_sort != "Name" && !VisibleColumns.Any(c => c.Key == _sort)) Sort("Name");
        else Refresh();
    }

    private void UpdateHeaders()
    {
        OnPropertyChanged(nameof(DeviceSummary));
        _diskTotal = _details.Values.Sum(d => d.Disk ?? 0);
        _networkTotal = _details.Values.Sum(d => d.Network ?? 0);
        foreach (var column in Columns)
        {
            column.Arrow = Arrow(column.Key);
            column.Total = column.Key switch
            {
                "Cpu" => Totals.Cpu,
                "Memory" => Totals.Memory,
                "Io" => Totals.Io,
                "Gpu" => _point?.Devices.Graphics.Max(g => g.BusyPct) is double busy ? $"{busy:0}%" : "—",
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
        double? Sum(Func<ProcessDetail, double?> select)
        {
            double total = 0;
            foreach (var entry in group)
            {
                if (Detail(entry) is not { } detail || select(detail) is not double amount) return null;
                total += amount;
            }
            return total;
        }
        return key switch
        {
            "Type" => group.Any(p => _windows.Contains(p.Pid)) ? "Приложение" : "Фоновый процесс",
            "Status" => group.All(p => Detail(p)?.Suspended == true) ? "Приостановлен" :
                group.Any(p => Detail(p)?.Suspended == false) ? "Работает" : null,
            "Publisher" => group.All(p => Detail(p)?.Publisher == info?.Publisher) ? info?.Publisher : null,
            "Command" => group.Count == 1 ? info?.Command : null,
            "Image" => info?.ImageName ?? first.Name,
            "Isolation" => group.All(p => Detail(p)?.Isolation == info?.Isolation) ? info?.Isolation : null,
            "Disk" => Sum(d => d.Disk),
            "Network" => Sum(d => d.Network),
            "Power" => Sum(d => d.Power),
            "Trend" => Sum(d => d.Trend),
            "Gpu" => group.Max(p => p.Gpu?.Busy),
            "Engine" => group.MaxBy(p => p.Gpu?.Busy)?.Gpu?.Engine,
            _ => null
        };
    }

    private ProcessCell Cell(ProcessColumn column, ProcessRow row)
    {
        static string Percent(double? value, double total) => value.HasValue && total > 0 ? $"{100 * value / total:0.##}%" : "—";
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
            "Gpu" when number != null => $"{number:0.#}%",
            "Power" or "Trend" when number != null => $"{number:N1} Мтакт/с",
            _ => extra?.ToString()
        };
        var bar = column.Key switch { "Cpu" => row.CpuBar, "Memory" => row.MemoryBar, "Io" => row.IoBar, _ => 0 };
        return new(column.Width, text ?? "—", bar, column.Key);
    }
}
