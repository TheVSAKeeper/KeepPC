using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed record ProcessTotals(string Cpu, string Memory, string Io, string Disk, string Network)
{
    public string Devices => $"Диск {Disk}    Сеть {Network}";
    internal static ProcessTotals From(HistoryPoint point, IReadOnlyList<ProcessLiveEntry> entries)
    {
        static string Percent(double? value) => value.HasValue ? $"{value:0.0}%" : "—";
        var memory = point.Memory;
        var disk = point.PhysicalDisks.Max(d => d.ActivePct);
        var rates = point.Devices.Network.Where(n => n.Connected != false)
            .Select(n => n.ReceiveBps + n.SendBps).OfType<double>().ToArray();
        var io = entries.Where(p => p.HasReadRate == true && p.HasWriteRate == true)
            .Select(p => p.ReadKbPerSec + p.WriteKbPerSec).ToArray();
        return new(Percent(point.Cpu.ProcessorTimePct),
            Percent(memory.TotalGb > 0 ? 100 * memory.UsedGb / memory.TotalGb : null),
            io.Length == 0 ? "—" : ProcessRate.Bytes(io.Sum() * 1024),
            Percent(disk), Metric.Speed(rates.Length == 0 ? null : rates.Sum()));
    }
}
