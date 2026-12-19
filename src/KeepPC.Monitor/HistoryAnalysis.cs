namespace KeepPC.Monitor;

public static class HistoryAnalysis
{
    public static string SampleKey(this HistoryReport report, long sequence) =>
        FormatKey(report.Samples.FirstOrDefault(point => point.Sequence == sequence)?.SourceSessionId ?? report.SessionId, sequence);

    public static string SampleKey(this HistoryReport report, HistoryPoint point) =>
        FormatKey(point.SourceSessionId ?? report.SessionId, point.Sequence);

    private static string FormatKey(Guid session, long sequence) => $"{session:N}/{sequence}";

    public static HistoryReport SelectSample(this HistoryReport report, string key)
    {
        var point = report.Samples.FirstOrDefault(p => report.SampleKey(p) == key)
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
        AddPeak("ProcessCPU", p => p.TopCpu.Count > 0 ? p.TopCpu[0].CpuRate : null);
        AddPeak("ProcessIO", p => p.TopIo.Count > 0 ? p.TopIo[0].IoRate : null);
        AddPeak("DiskRead", p => p.PhysicalDisks.Max(d => d.ReadMbPerSec));
        AddPeak("GPU", p => p.Devices.Graphics.Max(g => g.BusyPct));
        AddPeak("NetworkReceive", p => p.Devices.ExternalNetwork.ReceiveBps);
        AddPeak("NetworkSend", p => p.Devices.ExternalNetwork.SendBps);
        AddPeak("Network", p => p.Devices.ExternalNetwork.TotalBps);
        AddPeak("ProcessNetwork", p => p.TopNetwork.Count != 0 ? p.TopNetwork[0].NetworkBitsPerSec : null);
        AddPeak("ProcessNetworkReceive", p => p.NetworkProcesses.Max(n => n.Traffic?.IsRelay == true ? null : n.Traffic?.ReceiveBitsPerSec));
        AddPeak("ProcessNetworkSend", p => p.NetworkProcesses.Max(n => n.Traffic?.IsRelay == true ? null : n.Traffic?.SendBitsPerSec));
        AddPeak("RelayNetwork", p => p.NetworkProcesses.Max(n => n.Traffic?.IsRelay == true ? n.NetworkBitsPerSec : null));
        AddPeak("DiskWrite", p => p.PhysicalDisks.Max(d => d.WriteMbPerSec));
        return report with
        {
            Samples = samples.Where(p => peaks.ContainsKey(p.Sequence))
            .Select(p => p with { PeakMetrics = peaks[p.Sequence] }).ToArray()
        };
    }
}
