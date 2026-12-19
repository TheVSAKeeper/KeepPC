using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed record ProcessTotals(string Cpu, string Memory, string Io, string Disk, string Network)
{
    public string Devices => $"Диск {Disk}    Сеть {Network}";
    internal static ProcessTotals From(HistoryPoint point, IReadOnlyList<ProcessLiveEntry> entries)
    {
        static string Percent(double? value) => value.HasValue ? $"{value:0.0}%" : "–";
        var memory = point.Memory;
        var disk = point.PhysicalDisks.Max(d => d.ActivePct);
        var io = entries.Select(p => p.IoRate).OfType<double>().ToArray();
        return new(Percent(point.Cpu.ProcessorTimePct),
            Percent(memory.TotalGb > 0 ? 100 * memory.UsedGb / memory.TotalGb : null),
            io.Length == 0 ? "–" : ProcessRate.Bytes(io.Sum() * 1024),
            Percent(disk), Metric.Speed(point.Devices.ExternalNetwork.TotalBps));
    }
}
