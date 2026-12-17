namespace KeepPC.Monitor;

public static class HistoryAnalysis
{
    public static string SampleKey(this HistoryReport report, long sequence) => $"{report.SessionId:N}/{sequence}";

    public static HistoryReport SelectSample(this HistoryReport report, string key)
    {
        var point = report.Samples.FirstOrDefault(p => report.SampleKey(p.Sequence) == key)
            ?? throw new InvalidOperationException("Замер недоступен. Проверьте сеанс и срок хранения истории.");
        return report with { Samples = [point] };
    }

    public static HistoryReport Peaks(this HistoryReport report)
    {
        var samples = report.Samples;
        var peaks = new Dictionary<long, List<string>>();
        void AddPeak(string metric, Func<HistoryPoint, double?> measure)
        {
            var maximum = samples.Where(p => measure(p).HasValue).MaxBy(measure);
            if (maximum == null) return;
            if (!peaks.TryGetValue(maximum.Sequence, out var metrics))
            {
                metrics = [];
                peaks.Add(maximum.Sequence, metrics);
            }
            metrics.Add(metric);
        }

        AddPeak("CPU", p => p.Cpu.ProcessorTimePct);
        AddPeak("RAM", p => p.Memory.UsedGb);
        AddPeak("ProcessCPU", p => p.TopCpu.Count > 0 ? p.TopCpu[0].CpuPct : null);
        AddPeak("ProcessIO", p => p.TopIo.Count > 0 ? p.TopIo[0].ReadKbPerSec + p.TopIo[0].WriteKbPerSec : null);
        AddPeak("DiskRead", p => p.PhysicalDisks.Max(d => d.ReadMbPerSec));
        AddPeak("GPU", p => p.Devices.Graphics.Max(g => g.BusyPct));
        AddPeak("NetworkReceive", p => p.Devices.Network.Max(n => n.ReceiveBps));
        AddPeak("NetworkSend", p => p.Devices.Network.Max(n => n.SendBps));
        AddPeak("DiskWrite", p => p.PhysicalDisks.Max(d => d.WriteMbPerSec));
        return report with
        {
            Samples = samples.Where(p => peaks.ContainsKey(p.Sequence))
            .Select(p => p with { PeakMetrics = peaks[p.Sequence] }).ToArray()
        };
    }
}
