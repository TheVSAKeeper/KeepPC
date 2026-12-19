namespace KeepPC.Monitor;

internal readonly record struct SampleId(Guid Session, long Sequence)
{
    public override string ToString() => $"{Session:N}/{Sequence}";

    internal bool Matches(HistoryPoint point, Guid session) =>
        point.Sequence == Sequence && (point.SourceSessionId ?? session) == Session;

    internal static SampleId Parse(string key)
    {
        if (key.Length > 33 && key[32] == '/' && Guid.TryParseExact(key.AsSpan(0, 32), "N", out var session) &&
            long.TryParse(key.AsSpan(33), out long sequence))
        {
            var id = new SampleId(session, sequence);
            if (id.ToString() == key) return id;
        }
        throw Unavailable();
    }

    internal static InvalidOperationException Unavailable() =>
        new("Замер недоступен. Проверьте сеанс и срок хранения истории.");
}

public static class HistoryAnalysis
{
    public static string SampleKey(this HistoryReport report, long sequence) =>
        new SampleId(report.Samples.FirstOrDefault(point => point.Sequence == sequence)?.SourceSessionId ?? report.SessionId, sequence).ToString();

    public static string SampleKey(this HistoryReport report, HistoryPoint point) =>
        new SampleId(point.SourceSessionId ?? report.SessionId, point.Sequence).ToString();

    public static HistoryReport SelectSample(this HistoryReport report, string key) =>
        report.SelectSample(SampleId.Parse(key));

    internal static HistoryReport SelectSample(this HistoryReport report, SampleId id)
    {
        var point = report.Samples.FirstOrDefault(p => id.Matches(p, report.SessionId)) ?? throw SampleId.Unavailable();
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
