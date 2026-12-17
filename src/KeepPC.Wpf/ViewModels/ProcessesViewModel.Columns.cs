using KeepPC.Core;
using KeepPC.Monitor;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class ProcessesViewModel
{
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
