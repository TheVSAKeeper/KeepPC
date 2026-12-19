using System.Text;
using System.Text.Json;
using KeepPC.Cli.Models;
using KeepPC.Monitor;

namespace KeepPC.Cli.Formatting;

public static class ConsoleFormatter
{
    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, typeof(T), ReportJsonContext.Default);

    internal static void WriteHistory(Stream output, HistoryReport report)
    {
        JsonSerializer.Serialize(output, report, ReportJsonContext.Default.HistoryReport);
        output.Write(Encoding.UTF8.GetBytes(Environment.NewLine));
    }

    private static string CpuLoad(ProcessLiveEntry entry) => entry.CpuRate is double rate ? $"{rate:F1}%" : "n/a";
    private static string Total(double? value, bool megabytes = false) => value == null ? "n/a" : megabytes ? $"{value:F1}MB" : $"{value:F2}GB";
    private static string Transfer(double? rate) => rate.HasValue ? $"{rate:F0}KB/s" : "n/a";

    public static string FormatSnapshot(SnapshotReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Snapshot {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} ({r.SampleSeconds}s) | Procs: {r.ProcessCount}");
        sb.AppendLine($"CPU: ProcTime={r.Cpu.ProcessorTimePct?.ToString("F1") ?? "n/a"}% | ProcUtil={r.Cpu.ProcessorUtilityPct?.ToString("F1") ?? "n/a"}% | EstFreq={r.Cpu.FrequencyMhz?.ToString("F0") ?? "n/a"} MHz ({r.Cpu.LogicalProcessors} thr)");
        sb.AppendLine($"RAM: {r.Memory.UsedGb:F1}/{r.Memory.TotalGb:F1} GB (Free {r.Memory.FreeGb:F1} GB) | Commit: {r.Memory.CommitUsedGb:F1}/{r.Memory.CommitTotalGb:F1} GB | ModList: {r.Memory.ModifiedPageListMb?.ToString("F0") ?? "n/a"} MB | PageWrites/s: {r.Memory.PageWritesPerSec?.ToString("F0") ?? "n/a"}");
        if (r.Gpu is not null)
        {
            sb.AppendLine($"GPU: {r.Gpu.Name} | {r.Gpu.TempC:F1} C | {r.Gpu.PowerW:F1} W | GPU {r.Gpu.UtilizationPct:F0}% | VRAM {r.Gpu.VramUsedMb:F0}/{r.Gpu.VramTotalMb:F0} MB");
        }

        sb.AppendLine("Volumes: " + string.Join(" | ", r.Volumes.Select(v => $"{v.Drive} {v.FreeGb:F1}/{v.SizeGb:F0} GB ({v.FreePct:F1}%)")));
        var activeDisks = r.PhysicalDisks.Where(d => (d.ReadMbPerSec ?? 0) + (d.WriteMbPerSec ?? 0) > 0.05 || d.QueueLength > 0).ToList();
        if (activeDisks.Count > 0)
        {
            sb.AppendLine("Active disks: " + string.Join(" | ", activeDisks.Select(d => $"{d.Name} R={d.ReadMbPerSec?.ToString("F2") ?? "n/a"} W={d.WriteMbPerSec?.ToString("F2") ?? "n/a"} MB/s Q={d.QueueLength?.ToString("F0") ?? "n/a"}")));
        }
        else
        {
            sb.AppendLine(r.PhysicalDisks.Count == 0 || r.PhysicalDisks.Any(d => d.ReadMbPerSec is null || d.WriteMbPerSec is null || d.QueueLength is null) ? "Active disks: incomplete data" : "Active disks: idle");
        }

        AppendAnomalies(sb, r.Anomalies);
        AppendProcessSection(sb, "Top CPU", r.TopCpu.Take(5), p => $"{p.Name}({p.Pid}) CPU={CpuLoad(p)} WS={p.WorkingSetMb:F0}MB PM={p.PrivateMemoryMb:F0}MB");
        AppendProcessSection(sb, "Top I/O", r.TopIo.Take(5), p => $"{p.Name}({p.Pid}) R={Transfer(p.ReadRate)} W={Transfer(p.WriteRate)} TotW={Total(p.TotalWriteGb)}");
        AppendProcessSection(sb, "Top Cumulative Write", r.TopCumulativeWrite.Take(5), p => $"{p.Name}({p.Pid}) Write={Total(p.TotalWriteGb)} Read={Total(p.TotalReadGb)}");
        sb.Append(NetworkFormatter.Format(r.NetworkProcesses, r.Devices));
        return sb.ToString().TrimEnd();
    }

    public static string FormatDisk(DiskReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Disk report {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | ModPageList={r.ModifiedPageListMb?.ToString("F0") ?? "n/a"} MB | PageWrites/s={r.PageWritesPerSec?.ToString("F0") ?? "n/a"}");
        foreach (var v in r.Volumes)
        {
            sb.AppendLine($"  Vol {v.Drive} ({v.Label}): free {v.FreeGb:F1} / {v.SizeGb:F0} GB ({v.FreePct:F1}%)");
        }

        foreach (var d in r.PhysicalDisks)
        {
            sb.AppendLine($"  Disk {d.Name}: R={d.ReadMbPerSec?.ToString("F2") ?? "n/a"} MB/s W={d.WriteMbPerSec?.ToString("F2") ?? "n/a"} MB/s Q={d.QueueLength?.ToString("F0") ?? "n/a"} Active={d.ActivePct?.ToString("F0") ?? "n/a"}%");
        }

        sb.AppendLine($"SearchIndexer: PID={r.SearchIndexer.Pid?.ToString() ?? "-"} Read={Total(r.SearchIndexer.TotalReadMb, true)} Write={Total(r.SearchIndexer.TotalWriteMb, true)} Waiting={r.SearchIndexer.WaitingDocuments?.ToString("F0") ?? "-"} Windows.db={r.SearchIndexer.WindowsDb.SizeMb:F1}MB");
        sb.AppendLine($"NVIDIA nvlog.nvlgstg: exists={r.NvidiaNvlog.Exists} size={r.NvidiaNvlog.SizeMb:F2}MB lastWrite={r.NvidiaNvlog.LastWriteLocal:HH:mm:ss}");
        foreach (var log in r.EventLogs)
        {
            sb.AppendLine($"  Log {log.LogName}: {log.SizeMb:F1} MB / max {log.MaxSizeMb:F0} MB");
        }

        AppendAnomalies(sb, r.Anomalies);
        AppendProcessSection(sb, "Top Live I/O", r.TopLiveIo.Take(8), p => $"{p.Name}({p.Pid}) R={Transfer(p.ReadRate)} W={Transfer(p.WriteRate)}");
        AppendProcessSection(sb, "Top Cumulative Write", r.TopCumulativeWrite.Take(8), p => $"{p.Name}({p.Pid}) Write={Total(p.TotalWriteGb)} Read={Total(p.TotalReadGb)}");
        return sb.ToString().TrimEnd();
    }

    public static string FormatProcs(ProcsReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Processes {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | Total: {r.ProcessCount}");
        sb.AppendLine("Top groups by PrivateMemory:");
        foreach (var g in r.TopGroupsByMemory.Take(10))
        {
            sb.AppendLine($"  {g.Name} x{g.Count}: PM={g.SumPrivateMemoryMb:F0}MB WS={g.SumWorkingSetMb:F0}MB Handles={g.SumHandles?.ToString() ?? "–"} Threads={g.SumThreads}");
        }

        AppendProcessSection(sb, "Single-core spinners", r.SingleCoreSpinners, p => $"{p.Name}({p.Pid}) CPU={CpuLoad(p)} PM={p.PrivateMemoryMb:F0}MB TotW={Total(p.TotalWriteGb)}");
        AppendProcessSection(sb, "High Handles/Threads", r.HighHandlesOrThreads, p => $"{p.Name}({p.Pid}) Handles={p.Handles?.ToString() ?? "–"} Threads={p.Threads} PM={p.PrivateMemoryMb:F0}MB");
        AppendProcessSection(sb, "PrivateMemory >> WorkingSet", r.PrivateMemoryOutliers, p => $"{p.Name}({p.Pid}) PM={p.PrivateMemoryMb:F0}MB WS={p.WorkingSetMb:F0}MB");
        AppendProcessSection(sb, "Orphaned (Parent <DEAD>)", r.OrphanedInteresting, p => $"{p.Name}({p.Pid}) Parent={p.ParentName} PM={p.PrivateMemoryMb:F0}MB CPU={CpuLoad(p)}");
        sb.Append(NetworkFormatter.Format(r.NetworkProcesses, traffic: r.Traffic));
        return sb.ToString().TrimEnd();
    }

    public static string FormatHardware(HardwareReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Hardware {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"CPU: ProcTime={r.Cpu.ProcessorTimePct?.ToString("F1") ?? "n/a"}% | ProcUtil={r.Cpu.ProcessorUtilityPct?.ToString("F1") ?? "n/a"}% | EstFreq={r.Cpu.FrequencyMhz?.ToString("F0") ?? "n/a"} MHz");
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
            sb.AppendLine($"  {p.Name}({p.Pid}) Parent={p.ParentName} WS={p.WorkingSetMb:F0}MB Handles={p.Handles?.ToString() ?? "–"}");
        }

        AppendAnomalies(sb, r.Anomalies);
        return sb.ToString().TrimEnd();
    }

    public static string FormatStartup(StartupReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Startup {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss}");
        void Heading(string section, string title, int count)
        {
            var failures = r.Sources.Where(s => s.Section == section && s.Error != null).ToArray();
            string status = failures.Length == 0 ? count.ToString() : count == 0 ? "incomplete" : $"{count}, incomplete";
            sb.AppendLine($"{title} ({status}):");
            foreach (var failure in failures) sb.AppendLine($"  {failure.Name}: {failure.Error}");
        }

        void Entries(string section, string title, IReadOnlyList<StartupEntry> entries)
        {
            Heading(section, title, entries.Count);
            foreach (var entry in entries) sb.AppendLine($"  [{entry.State}] {entry.Name}: {entry.Command}");
        }

        Entries(nameof(r.RegistryRun), "Registry Run", r.RegistryRun);
        Entries(nameof(r.StartupFolders), "Startup Folders", r.StartupFolders);
        Entries(nameof(r.ScheduledTasks), "Non-Microsoft Scheduled Tasks", r.ScheduledTasks);
        Heading(nameof(r.AutoMonitoringDrivers), "Auto monitoring drivers", r.AutoMonitoringDrivers.Count);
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

        if (r.ChangedAnomalies.Count > 0)
        {
            sb.AppendLine("Changed anomalies:");
            foreach (var change in r.ChangedAnomalies) sb.AppendLine($"  {change}");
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

    public static string FormatSpace(SpaceReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Space {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | Root: {r.RootPath} (top {r.TopCount})");
        foreach (var d in r.Directories)
        {
            sb.AppendLine($"  {d.SizeGb,7:F2} GB  {d.Name}");
        }

        if (r.LargeRootFiles.Count > 0)
        {
            sb.AppendLine("Large root files (>=100 MB):");
            foreach (var f in r.LargeRootFiles)
            {
                sb.AppendLine($"  {f.SizeMb / 1024.0,7:F2} GB  {Path.GetFileName(f.Path)}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatStorage(StorageReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Storage {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | Disks: {r.Disks.Count}");
        foreach (var d in r.Disks)
        {
            var wear = d.WearPct is null ? "-" : $"{d.WearPct}%";
            var temp = d.TempC is null ? "-" : $"{d.TempC}C";
            var hrs = d.PowerOnHours is null ? "-" : $"{d.PowerOnHours}h";
            var unalloc = d.UnallocatedGb >= 0.5 ? $" | Unalloc={d.UnallocatedGb:F1}GB" : string.Empty;
            sb.AppendLine($"  Disk {d.Number}: {d.FriendlyName} ({d.BusType}/{d.MediaType}) {d.SizeGb:F1}GB{unalloc} | {d.HealthStatus} | Wear={wear} Temp={temp} Hrs={hrs}");
        }

        if (r.ShadowStorage.Count > 0)
        {
            sb.AppendLine("VSS Shadow Storage:");
            foreach (var v in r.ShadowStorage)
            {
                sb.AppendLine($"  {v.Volume} Used={v.Used} | Alloc={v.Allocated} | Max={v.Maximum}");
            }
        }

        AppendAnomalies(sb, r.Anomalies);
        return sb.ToString().TrimEnd();
    }

    public static string FormatErrors(ErrorsReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Errors {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss} | Window: {r.Days}d (Critical + Error)");
        foreach (var ch in r.Channels)
        {
            sb.AppendLine($"Channel: {ch.LogName} | Sampled={ch.SampledEvents}");
            if (!string.IsNullOrEmpty(ch.Error))
            {
                sb.AppendLine($"  Error: {ch.Error}");
                continue;
            }

            if (ch.TopGroups.Count == 0)
            {
                sb.AppendLine("  none");
                continue;
            }

            foreach (var g in ch.TopGroups)
            {
                var crit = g.CriticalCount > 0 ? $" (crit={g.CriticalCount})" : string.Empty;
                var detail = string.IsNullOrWhiteSpace(g.SampleDetail) ? string.Empty : $" – {g.SampleDetail}";
                sb.AppendLine($"  {g.Count,4}x  {g.Provider} [ID {g.EventId}]{crit}{detail}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatServices(ServicesReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Services {r.CapturedAtLocal:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"AuditPolicy: ProcessCreationIncludeCmdLine_Enabled={r.AuditPolicy.ProcessCreationIncludeCmdLine?.ToString() ?? "-"} | SCENoApplyLegacyAuditPolicy={r.AuditPolicy.SceNoApplyLegacyAuditPolicy?.ToString() ?? "-"}");
        sb.AppendLine("Key services:");
        foreach (var s in r.KeyServices)
        {
            sb.AppendLine($"  {s.Name}: {s.State} ({s.StartMode})");
        }

        sb.AppendLine($"Broken auto-start paths ({r.BrokenAutoPaths.Count}):");
        foreach (var b in r.BrokenAutoPaths)
        {
            sb.AppendLine($"  {b.Name} ({b.StartMode}, {b.State}): {b.NormalizedPath}");
        }

        sb.AppendLine($"Duplicate auto-start binaries ({r.DuplicateAutoBinaries.Count}):");
        foreach (var d in r.DuplicateAutoBinaries)
        {
            sb.AppendLine($"  [{string.Join(", ", d.ServiceNames)}] -> {d.NormalizedPath}");
        }

        AppendAnomalies(sb, r.Anomalies);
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

    private static string Signed(double? value) => value is null ? "n/a" : value >= 0 ? $"+{value:F1}" : $"{value:F1}";
}
