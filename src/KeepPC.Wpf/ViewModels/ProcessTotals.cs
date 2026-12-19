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
        double? io = null;
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].IoRate is double rate) io = io.GetValueOrDefault() + rate;
        return new(Percent(point.Cpu.ProcessorTimePct),
            Percent(memory.TotalGb > 0 ? 100 * memory.UsedGb / memory.TotalGb : null),
            ProcessRate.Bytes(io * 1024),
            Percent(disk), Metric.Speed(point.Devices.ExternalNetwork.TotalBps));
    }
}
