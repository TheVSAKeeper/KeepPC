using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

internal sealed class ProcessValues(HistoryPoint? point, IReadOnlyList<ProcessLiveEntry> entries,
    IReadOnlyDictionary<int, ProcessDetail> details, IReadOnlySet<int> windows)
{
    private readonly double _diskTotal = entries.Sum(e => e.DiskBytesPerSec ?? 0);
    private readonly double _networkTotal = entries.Sum(e => e.Traffic?.IsRelay == true ? 0 : e.NetworkBitsPerSec ?? 0)
        + (point?.Devices.Traffic?.Unattributed?.TotalBitsPerSec ?? 0);

    private ProcessDetail? Detail(ProcessLiveEntry entry) => details.GetValueOrDefault(entry.Pid);

    private double? Unassigned(string key)
    {
        var traffic = point?.Devices.Traffic?.Unattributed;
        return key switch
        {
            "Network" => traffic?.TotalBitsPerSec,
            "NetworkReceive" => traffic?.ReceiveBitsPerSec,
            "NetworkSend" => traffic?.SendBitsPerSec,
            _ => null
        };
    }

    internal void InsertUnassigned(List<ProcessRow> rows, int afterPins, string sort, bool descending, bool grouped, string query)
    {
        const string Label = "Не распределено";
        if (Unassigned("Network") is not > 0 || !Label.Contains(query, StringComparison.OrdinalIgnoreCase)) return;
        int index = grouped ? afterPins : rows.Count;
        if (!grouped && Unassigned(sort) is double value)
        {
            index = afterPins;
            while (index < rows.Count && Extra(sort, rows[index].Members) is double other &&
                (descending ? other >= value : other <= value)) index++;
        }
        rows.Insert(index, new(Label, null, null, null, null) { Unattributed = true });
    }

    internal object? Extra(string key, IReadOnlyList<ProcessLiveEntry> group)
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
            "Type" => group.Any(p => windows.Contains(p.Pid)) ? "Приложение" : "Фоновый процесс",
            "Status" => group.All(p => Detail(p)?.Suspended == true) ? "Приостановлен" :
                group.Any(p => Detail(p)?.Suspended == false) ? "Работает" : null,
            "Publisher" => group.All(p => Detail(p)?.Publisher == info?.Publisher) ? info?.Publisher : null,
            "Command" => group.Count == 1 ? info?.Command : null,
            "Image" => info?.ImageName ?? first.Name,
            "Isolation" => group.All(p => Detail(p)?.Isolation == info?.Isolation) ? info?.Isolation : null,
            "Disk" => Sum(e => e.DiskBytesPerSec),
            "Network" => Sum(e => e.NetworkBitsPerSec),
            "NetworkReceive" => Sum(e => e.Traffic?.ReceiveBitsPerSec),
            "NetworkSend" => Sum(e => e.Traffic?.SendBitsPerSec),
            "Power" => Sum(e => Detail(e)?.Power),
            "Trend" => Sum(e => Detail(e)?.Trend),
            "Gpu" => group.Max(p => p.Gpu?.Busy),
            "Engine" => group.MaxBy(p => p.Gpu?.Busy)?.Gpu?.Engine,
            _ => null
        };
    }

    internal ProcessCell Cell(ProcessColumn column, ProcessRow row)
    {
        static string Percent(double? value, double total) => value.HasValue && total > 0 ? $"{100 * value / total:0.0}%" : "–";
        var extra = row.Unattributed ? Unassigned(column.Key) : Extra(column.Key, row.Members);
        if (row.Unattributed && extra == null) return new(column, "–", 0, column.Key);
        var number = extra as double?;
        string? text = column.Key switch
        {
            "Pid" => row.Pid,
            "Cpu" => row.CpuText,
            "Memory" => column.Percent ? Percent(row.Memory, (point?.Memory.TotalGb ?? 0) * 1024) : $"{row.Memory:N1}",
            "Io" => ProcessRate.Bytes(row.Io * 1024),
            "Disk" => column.Percent ? Percent(number, _diskTotal) : ProcessRate.Bytes(number),
            "NetworkReceive" or "NetworkSend" => Metric.Speed(number),
            "Network" => column.Percent && !row.Relay ? Percent(number, _networkTotal) : Metric.Speed(number),
            "Gpu" when number != null => $"{number:0.0}%",
            "Power" or "Trend" when number != null => $"{number:N1} Мтакт/с",
            _ => extra?.ToString()
        };
        var bar = column.Key switch { "Cpu" => row.CpuBar, "Memory" => row.MemoryBar, "Io" => row.IoBar, _ => 0 };
        return new(column, text ?? "–", bar, column.Key);
    }
}
