namespace KeepPC.Core;

public interface IProcessDiagnostics
{
    public int Pid { get; }
    public string Name { get; }
    public DateTimeOffset? StartedAtUtc { get; }
    public int Threads { get; }
    public double PrivateMemoryMb { get; }
    public double WorkingSetMb { get; }
    public double? TotalWriteGb { get; }
    public double? WriteRate { get; }
    public double? CpuRate { get; }
}

public static class Diagnostics
{
    public static double? RankedCpu(int pid, double? cpuRate) => pid == 0 ? null : cpuRate;

    public static double? Round(double? value, int digits) =>
        value is double number ? Math.Round(number, digits) : null;

    public static bool HasCpuSkew(CpuSummary cpu) =>
        cpu.ProcessorUtilityPct is double utility && cpu.ProcessorTimePct is double time &&
        Math.Abs(utility - time) >= 35;

    public static List<AnomalyItem> EvaluateSnapshotAnomalies(
        CpuSummary cpu,
        MemorySummary memory,
        IReadOnlyList<VolumeSummary> volumes,
        IReadOnlyList<PhysicalDiskSummary> disks,
        IReadOnlyList<ProcessLiveEntry> processes) =>
        EvaluateAnomalies(cpu, memory, volumes, disks, processes);

    public static List<AnomalyItem> EvaluateAnomalies<T>(CpuSummary cpu, MemorySummary memory,
        IReadOnlyList<VolumeSummary> volumes, IReadOnlyList<PhysicalDiskSummary> disks,
        IReadOnlyList<T> processes) where T : IProcessDiagnostics
    {
        var items = new List<AnomalyItem>();

        foreach (var v in volumes)
        {
            if (v.FreePct < 10.0)
            {
                items.Add(new AnomalyItem(AnomalySeverity.Critical, "DiskSpace", $"Диск {v.Drive} свободно {v.FreeGb:F1} ГБ ({v.FreePct:F1}% < 10%)") { Subject = v.Drive });
            }
            else if (v.FreePct < 15.0)
            {
                items.Add(new AnomalyItem(AnomalySeverity.Warning, "DiskSpace", $"Диск {v.Drive} свободно {v.FreeGb:F1} ГБ ({v.FreePct:F1}% < 15%)") { Subject = v.Drive });
            }
        }

        foreach (var d in disks)
        {
            if (d.WriteMbPerSec is not >= 30.0 && d.QueueLength is not >= 4.0) continue;
            items.Add(new AnomalyItem(
                d.WriteMbPerSec >= 80.0 ? AnomalySeverity.Critical : AnomalySeverity.Warning,
                "DiskIO",
                $"Диск {d.Name}: запись {d.WriteMbPerSec?.ToString("F1") ?? "н/д"} МБ/с, очередь {d.QueueLength?.ToString("F0") ?? "н/д"}")
            { Subject = d.Name });
        }

        Span<int> writers = stackalloc int[5];
        Span<int> memoryOutliers = stackalloc int[3];
        int writerCount = 0, memoryCount = 0;
        List<string>? heavySpinners = null;
        double spinnerThreshold = 100.0 / Math.Max(1, cpu.LogicalProcessors) * 0.9;
        for (int i = 0; i < processes.Count; i++)
        {
            var p = processes[i];
            if (p.TotalWriteGb >= 50.0 || p.WriteRate >= 10_240.0)
                writerCount = RankWriter(processes, writers, writerCount, i);
            if (memoryCount < memoryOutliers.Length && p.PrivateMemoryMb >= 2048.0 && p.PrivateMemoryMb >= p.WorkingSetMb * 2.0)
                memoryOutliers[memoryCount++] = i;
            if (RankedCpu(p.Pid, p.CpuRate) >= spinnerThreshold && p.Threads <= 8 && p.PrivateMemoryMb >= 512.0)
                (heavySpinners ??= []).Add($"{p.Name}({p.Pid})");
        }

        foreach (int index in writers[..writerCount])
        {
            var p = processes[index];
            items.Add(new AnomalyItem(
                p.TotalWriteGb >= 200.0 || p.WriteRate >= 25_600.0 ? AnomalySeverity.Critical : AnomalySeverity.Warning,
                "ProcessWrite",
                $"{p.Name} (PID {p.Pid}): текущая запись {(p.WriteRate / 1024.0)?.ToString("F1") ?? "н/д"} МБ/с, накоплено {p.TotalWriteGb?.ToString("F1") ?? "н/д"} ГБ")
            { Subject = $"{p.Name}/{p.Pid}/{p.StartedAtUtc?.UtcTicks}" });
        }

        if (HasCpuSkew(cpu))
        {
            items.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "CpuCounter",
                $"Перекос счётчиков ЦП: ProcTime={cpu.ProcessorTimePct:F0}% vs ProcUtil={cpu.ProcessorUtilityPct:F0}%")
            { Subject = "machine" });
        }

        foreach (int index in memoryOutliers[..memoryCount])
        {
            var p = processes[index];
            items.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "Memory",
                $"{p.Name} (PID {p.Pid}): PrivateMemory {p.PrivateMemoryMb:F0} МБ при WorkingSet {p.WorkingSetMb:F0} МБ")
            { Subject = $"{p.Name}/{p.Pid}/{p.StartedAtUtc?.UtcTicks}" });
        }

        if (heavySpinners != null)
        {
            items.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "CpuSpinner",
                $"Процессы с загрузкой ~1 ядра и >512 МБ RAM: {string.Join(", ", heavySpinners)}")
            { Subject = "machine" });
        }

        if (memory.FreeGb < 4.0)
        {
            items.Add(new AnomalyItem(AnomalySeverity.Warning, "Memory", $"Мало свободной RAM: {memory.FreeGb:F1} ГБ из {memory.TotalGb:F1} ГБ") { Subject = "machine" });
        }

        return items;
    }

    private static int RankWriter<T>(IReadOnlyList<T> processes, Span<int> writers, int count, int index)
        where T : IProcessDiagnostics
    {
        double? rate = processes[index].WriteRate;
        int position = count;
        while (position > 0 && Nullable.Compare(rate, processes[writers[position - 1]].WriteRate) > 0)
        {
            if (position < writers.Length) writers[position] = writers[position - 1];
            position--;
        }
        if (position < writers.Length) writers[position] = index;
        return Math.Min(count + 1, writers.Length);
    }
}
