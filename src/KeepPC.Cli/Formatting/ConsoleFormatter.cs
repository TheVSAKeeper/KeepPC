using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeepPC.Cli.Models;

namespace KeepPC.Cli.Formatting;

public static class ConsoleFormatter
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public static string FormatSnapshot(SnapshotReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Snapshot {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} ({r.SampleSeconds}s) | Procs: {r.ProcessCount}");
        sb.AppendLine($"CPU: ProcTime={r.Cpu.ProcessorTimePct:F1}% | ProcUtil={r.Cpu.ProcessorUtilityPct:F1}% | Freq={r.Cpu.FrequencyMhz:F0} MHz ({r.Cpu.LogicalProcessors} thr)");
        sb.AppendLine($"RAM: {r.Memory.UsedGb:F1}/{r.Memory.TotalGb:F1} GB (Free {r.Memory.FreeGb:F1} GB) | Commit: {r.Memory.CommitUsedGb:F1}/{r.Memory.CommitTotalGb:F1} GB | ModList: {r.Memory.ModifiedPageListMb:F0} MB | PageWrites/s: {r.Memory.PageWritesPerSec:F0}");
        if (r.Gpu is not null)
        {
            sb.AppendLine($"GPU: {r.Gpu.Name} | {r.Gpu.TempC:F1} C | {r.Gpu.PowerW:F1} W | GPU {r.Gpu.UtilizationPct:F0}% | VRAM {r.Gpu.VramUsedMb:F0}/{r.Gpu.VramTotalMb:F0} MB");
        }

        sb.AppendLine("Volumes: " + string.Join(" | ", r.Volumes.Select(v => $"{v.Drive} {v.FreeGb:F1}/{v.SizeGb:F0} GB ({v.FreePct:F1}%)")));
        var activeDisks = r.PhysicalDisks.Where(d => d.ReadMbPerSec + d.WriteMbPerSec > 0.05 || d.QueueLength > 0).ToList();
        if (activeDisks.Count > 0)
        {
            sb.AppendLine("Active disks: " + string.Join(" | ", activeDisks.Select(d => $"{d.Name} R={d.ReadMbPerSec:F2} W={d.WriteMbPerSec:F2} MB/s Q={d.QueueLength:F0}")));
        }
        else
        {
            sb.AppendLine("Active disks: idle");
        }

        AppendAnomalies(sb, r.Anomalies);
        AppendProcessSection(sb, "Top CPU", r.TopCpu.Take(5), p => $"{p.Name}({p.Pid}) CPU={p.CpuPct:F1}% WS={p.WorkingSetMb:F0}MB PM={p.PrivateMemoryMb:F0}MB");
        AppendProcessSection(sb, "Top I/O", r.TopIo.Take(5), p => $"{p.Name}({p.Pid}) R={p.ReadKbPerSec:F0}KB/s W={p.WriteKbPerSec:F0}KB/s TotW={p.TotalWriteGb:F2}GB");
        AppendProcessSection(sb, "Top Cumulative Write", r.TopCumulativeWrite.Take(5), p => $"{p.Name}({p.Pid}) Write={p.TotalWriteGb:F2}GB Read={p.TotalReadGb:F2}GB");
        return sb.ToString().TrimEnd();
    }

    public static string FormatDisk(DiskReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Disk report {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | ModPageList={r.ModifiedPageListMb:F0} MB | PageWrites/s={r.PageWritesPerSec:F0}");
        foreach (var v in r.Volumes)
        {
            sb.AppendLine($"  Vol {v.Drive} ({v.Label}): free {v.FreeGb:F1} / {v.SizeGb:F0} GB ({v.FreePct:F1}%)");
        }

        foreach (var d in r.PhysicalDisks)
        {
            sb.AppendLine($"  Disk {d.Name}: R={d.ReadMbPerSec:F2} MB/s W={d.WriteMbPerSec:F2} MB/s Q={d.QueueLength:F0} Active={d.ActivePct:F0}%");
        }

        sb.AppendLine($"SearchIndexer: PID={r.SearchIndexer.Pid?.ToString() ?? "-"} Read={r.SearchIndexer.TotalReadMb:F1}MB Write={r.SearchIndexer.TotalWriteMb:F1}MB Waiting={r.SearchIndexer.WaitingDocuments?.ToString("F0") ?? "-"} Windows.db={r.SearchIndexer.WindowsDb.SizeMb:F1}MB");
        sb.AppendLine($"NVIDIA nvlog.nvlgstg: exists={r.NvidiaNvlog.Exists} size={r.NvidiaNvlog.SizeMb:F2}MB lastWrite={r.NvidiaNvlog.LastWriteLocal:HH:mm:ss}");
        foreach (var log in r.EventLogs)
        {
            sb.AppendLine($"  Log {log.LogName}: {log.SizeMb:F1} MB / max {log.MaxSizeMb:F0} MB");
        }

        AppendAnomalies(sb, r.Anomalies);
        AppendProcessSection(sb, "Top Live I/O", r.TopLiveIo.Take(8), p => $"{p.Name}({p.Pid}) R={p.ReadKbPerSec:F0}KB/s W={p.WriteKbPerSec:F0}KB/s");
        AppendProcessSection(sb, "Top Cumulative Write", r.TopCumulativeWrite.Take(8), p => $"{p.Name}({p.Pid}) Write={p.TotalWriteGb:F2}GB Read={p.TotalReadGb:F2}GB");
        return sb.ToString().TrimEnd();
    }

    public static string FormatProcs(ProcsReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Processes {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | Total: {r.ProcessCount}");
        sb.AppendLine("Top groups by PrivateMemory:");
        foreach (var g in r.TopGroupsByMemory.Take(10))
        {
            sb.AppendLine($"  {g.Name} x{g.Count}: PM={g.SumPrivateMemoryMb:F0}MB WS={g.SumWorkingSetMb:F0}MB Handles={g.SumHandles} Threads={g.SumThreads}");
        }

        AppendProcessSection(sb, "Single-core spinners", r.SingleCoreSpinners, p => $"{p.Name}({p.Pid}) CPU={p.CpuPct:F1}% PM={p.PrivateMemoryMb:F0}MB TotW={p.TotalWriteGb:F2}GB");
        AppendProcessSection(sb, "High Handles/Threads", r.HighHandlesOrThreads, p => $"{p.Name}({p.Pid}) Handles={p.Handles} Threads={p.Threads} PM={p.PrivateMemoryMb:F0}MB");
        AppendProcessSection(sb, "PrivateMemory >> WorkingSet", r.PrivateMemoryOutliers, p => $"{p.Name}({p.Pid}) PM={p.PrivateMemoryMb:F0}MB WS={p.WorkingSetMb:F0}MB");
        AppendProcessSection(sb, "Orphaned (Parent <DEAD>)", r.OrphanedInteresting, p => $"{p.Name}({p.Pid}) Parent={p.ParentName} PM={p.PrivateMemoryMb:F0}MB CPU={p.CpuPct:F1}%");
        return sb.ToString().TrimEnd();
    }

    public static string FormatHardware(HardwareReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Hardware {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"CPU: ProcTime={r.Cpu.ProcessorTimePct:F1}% | ProcUtil={r.Cpu.ProcessorUtilityPct:F1}% | Freq={r.Cpu.FrequencyMhz:F0} MHz");
        sb.AppendLine($"Power: {r.ActivePowerScheme}");
        if (r.Gpu is not null)
        {
            sb.AppendLine($"GPU: {r.Gpu.Name} | {r.Gpu.TempC:F1} C | {r.Gpu.PowerW:F1} W | GPU {r.Gpu.UtilizationPct:F0}% | VRAM {r.Gpu.VramUsedMb:F0}/{r.Gpu.VramTotalMb:F0} MB");
        }

        sb.AppendLine("Monitoring drivers:");
        foreach (var d in r.MonitoringDrivers)
        {
            sb.AppendLine($"  {d.Name}: {d.State} ({d.StartMode})");
        }

        sb.AppendLine("Monitoring processes:");
        foreach (var p in r.MonitoringProcesses)
        {
            sb.AppendLine($"  {p.Name}({p.Pid}) Parent={p.ParentName} WS={p.WorkingSetMb:F0}MB Handles={p.Handles}");
        }

        AppendAnomalies(sb, r.Anomalies);
        return sb.ToString().TrimEnd();
    }

    public static string FormatStartup(StartupReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Startup {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss}");
        AppendStartupSection(sb, "Registry Run", r.RegistryRun);
        AppendStartupSection(sb, "Startup Folders", r.StartupFolders);
        AppendStartupSection(sb, "Non-Microsoft Scheduled Tasks", r.ScheduledTasks);
        sb.AppendLine("Auto monitoring drivers:");
        foreach (var d in r.AutoMonitoringDrivers)
        {
            sb.AppendLine($"  {d.Name} ({d.StartMode}, {d.State})");
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatEventLog(EventLogReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"EventLog {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss}");
        foreach (var ch in r.Channels)
        {
            sb.AppendLine($"Channel: {ch.File.LogName} | File={ch.File.SizeMb:F1}MB / Max={ch.File.MaxSizeMb:F0}MB | Sampled({ch.WindowMinutes}m)={ch.SampledEvents}");
            if (!string.IsNullOrEmpty(ch.Error))
            {
                sb.AppendLine($"  Error: {ch.Error}");
                continue;
            }

            if (ch.TopEventIds.Count > 0)
            {
                sb.AppendLine("  Top IDs: " + string.Join(", ", ch.TopEventIds.Select(x => $"ID {x.Key}={x.Count}")));
            }

            if (ch.TopImages.Count > 0)
            {
                sb.AppendLine("  Top Images: " + string.Join(", ", ch.TopImages.Take(8).Select(x => $"{x.Key}={x.Count}")));
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatDiff(SnapshotDiffReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Diff {r.Before:HH:mm:ss} -> {r.After:HH:mm:ss}");
        sb.AppendLine($"CPU ProcTime: {Signed(r.CpuTimeDeltaPct)}% | ProcUtil: {Signed(r.CpuUtilDeltaPct)}% | RAM: {Signed(r.RamUsedDeltaGb)} GB | Procs: {(r.ProcessCountDelta >= 0 ? "+" : string.Empty)}{r.ProcessCountDelta}");
        if (r.VolumeFreeDeltas.Count > 0)
        {
            sb.AppendLine("Volumes: " + string.Join(" | ", r.VolumeFreeDeltas));
        }

        if (r.ResolvedAnomalies.Count > 0)
        {
            sb.AppendLine("Resolved anomalies:");
            foreach (var a in r.ResolvedAnomalies)
            {
                sb.AppendLine($"  - {a}");
            }
        }

        if (r.NewAnomalies.Count > 0)
        {
            sb.AppendLine("New anomalies:");
            foreach (var a in r.NewAnomalies)
            {
                sb.AppendLine($"  + {a}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendAnomalies(StringBuilder sb, IReadOnlyList<AnomalyItem> anomalies)
    {
        if (anomalies.Count == 0)
        {
            sb.AppendLine("Anomalies: none");
            return;
        }

        sb.AppendLine($"Anomalies ({anomalies.Count}):");
        foreach (var a in anomalies)
        {
            sb.AppendLine($"  [{a.Severity}] {a.Category}: {a.Summary}");
        }
    }

    private static void AppendProcessSection(StringBuilder sb, string title, IEnumerable<ProcessLiveEntry> items, Func<ProcessLiveEntry, string> format)
    {
        var list = items.ToList();
        if (list.Count == 0)
        {
            return;
        }

        sb.AppendLine($"{title}:");
        foreach (var p in list)
        {
            sb.AppendLine($"  {format(p)}");
        }
    }

    private static void AppendStartupSection(StringBuilder sb, string title, IReadOnlyList<StartupEntry> entries)
    {
        sb.AppendLine($"{title} ({entries.Count}):");
        foreach (var e in entries)
        {
            sb.AppendLine($"  [{e.State}] {e.Name}: {e.Command}");
        }
    }

    private static string Signed(double value) => value >= 0 ? $"+{value:F1}" : $"{value:F1}";
}
