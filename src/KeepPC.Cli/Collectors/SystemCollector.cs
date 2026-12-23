using System.Globalization;
using System.Text.RegularExpressions;
using KeepPC.Cli.Models;
using KeepPC.Windows;

namespace KeepPC.Cli.Collectors;

public static partial class SystemCollector
{
    private const double Gb = 1024.0 * 1024.0 * 1024.0;

    private static readonly string[] MonitoredDriverPatterns =
    [
        "winring", "inpout", "amd3d", "amdppm", "sysmondrv", "rtcore"
    ];

    private static readonly string[] MonitoredProcessPatterns =
    [
        "gcc", "fancontrol", "openrgb", "aoruslcd", "gvfps", "gvfvsdk", "gv.presentmon",
        "presentmon_x64", "fvcontainer", "nvdisplay.container", "nvcontainer", "hwinfo", "rtss"
    ];

    public static SnapshotReport CollectSnapshot(int sampleSeconds = 3)
    {
        DiagnosticOptions.Validate("--seconds", sampleSeconds);
        var sample = SampleLiveMetrics(sampleSeconds);
        var volumes = CollectVolumes();
        var gpu = CollectGpu();

        var topCpu = sample.Processes
            .Where(p => Diagnostics.RankedCpu(p.Pid, p.CpuRate).HasValue)
            .OrderByDescending(p => p.CpuPct)
            .Take(8)
            .ToList();
        var topIo = sample.Processes
            .Where(p => p.IoRate > 50)
            .OrderByDescending(p => p.IoRate)
            .Take(8)
            .ToList();
        var topMem = sample.Processes.OrderByDescending(p => p.PrivateMemoryMb).Take(8).ToList();
        var topCumWrite = sample.Processes
            .Where(p => p.TotalWriteGb >= 1.0)
            .OrderByDescending(p => p.TotalWriteGb)
            .Take(8)
            .ToList();

        var anomalies = Diagnostics.EvaluateSnapshotAnomalies(sample.Cpu, sample.Memory, volumes, sample.PhysicalDisks, sample.Processes);

        return new SnapshotReport(
            sample.CapturedAtUtc.ToLocalTime(),
            sampleSeconds,
            sample.Processes.Count,
            sample.Cpu,
            sample.Memory,
            volumes,
            sample.PhysicalDisks,
            gpu,
            topCpu,
            topIo,
            topMem,
            topCumWrite,
            anomalies)
        {
            Devices = sample.Devices,
            NetworkProcesses = NetworkProcess.Measured(sample.Processes)
        };
    }

    public static DiskReport CollectDisk(int sampleSeconds = 3)
    {
        DiagnosticOptions.Validate("--seconds", sampleSeconds);
        var sample = SampleLiveMetrics(sampleSeconds);
        var volumes = CollectVolumes();

        var searchProc = sample.Processes.FirstOrDefault(p => p.Name.Equals("SearchIndexer", StringComparison.OrdinalIgnoreCase));
        var windowsDb = FileMetric.Inspect(@"C:\ProgramData\Microsoft\Search\Data\Applications\Windows\Windows.db");
        var search = new SearchIndexerSummary(
            searchProc?.Pid,
            Diagnostics.Round(searchProc?.TotalReadGb * 1024.0, 1),
            Diagnostics.Round(searchProc?.TotalWriteGb * 1024.0, 1),
            sample.SearchWaitingDocuments,
            sample.SearchDocumentsInProgress,
            windowsDb);

        var nvlog = FileMetric.Inspect(@"C:\ProgramData\NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg");
        var eventLogs = EventLogCollector.CollectFileSummaries();

        var topLiveIo = sample.Processes
            .Where(p => p.IoRate > 50)
            .OrderByDescending(p => p.IoRate)
            .Take(12)
            .ToList();
        var topCumWrite = sample.Processes
            .Where(p => p.TotalWriteGb >= 0.5)
            .OrderByDescending(p => p.TotalWriteGb)
            .Take(12)
            .ToList();

        var anomalies = EvaluateDiskAnomalies(volumes, sample.PhysicalDisks, sample.Memory, sample.Processes, search, nvlog, eventLogs);

        return new DiskReport(
            sample.CapturedAtUtc.ToLocalTime(),
            volumes,
            sample.PhysicalDisks,
            sample.Memory.ModifiedPageListMb,
            sample.Memory.PageWritesPerSec,
            topLiveIo,
            topCumWrite,
            search,
            nvlog,
            eventLogs,
            anomalies);
    }

    public static ProcsReport CollectProcs(int sampleSeconds = 3)
    {
        DiagnosticOptions.Validate("--seconds", sampleSeconds);
        var sample = SampleLiveMetrics(sampleSeconds);
        var oneCorePct = 100.0 / Math.Max(1, sample.Cpu.LogicalProcessors);

        var groups = sample.Processes
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessGroupSummary(
                g.Key,
                g.Count(),
                Math.Round(g.Sum(x => x.WorkingSetMb), 0),
                Math.Round(g.Sum(x => x.PrivateMemoryMb), 0),
                ProcessLiveEntry.CountHandles(g),
                g.Sum(x => x.Threads)))
            .OrderByDescending(g => g.SumPrivateMemoryMb)
            .Take(15)
            .ToList();

        var spinners = sample.Processes
            .Where(p => Diagnostics.RankedCpu(p.Pid, p.CpuRate) >= oneCorePct * 0.85)
            .OrderByDescending(p => p.CpuPct)
            .Take(12)
            .ToList();

        var highHandles = sample.Processes
            .Where(p => p.Handles >= 3000 || p.Threads >= 120)
            .OrderByDescending(p => p.Handles)
            .Take(12)
            .ToList();

        var pmOutliers = sample.Processes
            .Where(p => p.PrivateMemoryMb >= 1024 && p.PrivateMemoryMb >= p.WorkingSetMb * 1.5)
            .OrderByDescending(p => p.PrivateMemoryMb - p.WorkingSetMb)
            .Take(10)
            .ToList();

        var ignoredOrphanNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Idle", "System", "Registry", "smss", "csrss", "wininit", "winlogon", "explorer", "svchost", "dwm"
        };
        var orphans = sample.Processes
            .Where(p => !p.ParentAlive && p.ParentPid > 4 && !ignoredOrphanNames.Contains(p.Name) && (p.PrivateMemoryMb >= 20 || p.CpuRate >= 0.5 || IsMonitoredProcess(p.Name)))
            .OrderByDescending(p => p.PrivateMemoryMb)
            .Take(15)
            .ToList();

        return new ProcsReport(
            sample.CapturedAtUtc.ToLocalTime(),
            sample.Processes.Count,
            groups,
            spinners,
            highHandles,
            pmOutliers,
            orphans)
        {
            Traffic = sample.Devices.Traffic,
            NetworkProcesses = NetworkProcess.Measured(sample.Processes)
        };
    }

    public static HardwareReport CollectHardware()
    {
        var sample = SampleLiveMetrics(2);
        var powerScheme = ReadActivePowerScheme();
        var gpu = CollectGpu();
        var drivers = Win32.EnumerateServices(driversOnly: true)
            .Where(d => IsMonitoredDriver(d.Name))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new DriverStatus(d.Name, d.DisplayName, d.State, d.StartMode, d.Path))
            .ToList();

        var monProcs = sample.Processes
            .Where(p => IsMonitoredProcess(p.Name))
            .OrderByDescending(p => p.PrivateMemoryMb)
            .ToList();

        var anomalies = new List<AnomalyItem>();
        if (Diagnostics.HasCpuSkew(sample.Cpu))
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "CPU",
                $"Перекос счётчиков ЦП: ProcTime={sample.Cpu.ProcessorTimePct:F0}% vs ProcUtil={sample.Cpu.ProcessorUtilityPct:F0}%"));
        }

        if (drivers.Any(d => d.Name.Contains("amd3d", StringComparison.OrdinalIgnoreCase) && d.State == "Running") &&
            !powerScheme.Contains("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase))
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "Power",
                $"На системе с AMD 3D V-Cache активна не «Сбалансированная» схема питания: {powerScheme}"));
        }

        var presentMonCount = monProcs.Count(p => p.Name.Contains("presentmon", StringComparison.OrdinalIgnoreCase));
        if (presentMonCount > 1)
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "Monitoring",
                $"Запущено несколько экземпляров PresentMon ({presentMonCount} шт.)"));
        }

        var runningMsr = drivers.Where(d => d.State == "Running" && (d.Name.Contains("winring", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("inpout", StringComparison.OrdinalIgnoreCase))).ToList();
        if (runningMsr.Count > 0)
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Info,
                "Drivers",
                $"Загружены низкоуровневые драйверы мониторинга: {string.Join(", ", runningMsr.Select(d => d.Name))}"));
        }

        return new HardwareReport(
            sample.CapturedAtUtc.ToLocalTime(),
            sample.Cpu,
            powerScheme,
            gpu,
            drivers,
            monProcs,
            anomalies);
    }

    public static SnapshotDiffReport ComputeDiff(SnapshotReport before, SnapshotReport after)
    {
        var volDeltas = new List<string>();
        var beforeVols = before.Volumes.ToDictionary(v => v.Drive, StringComparer.OrdinalIgnoreCase);
        foreach (var v in after.Volumes)
        {
            if (beforeVols.TryGetValue(v.Drive, out var bv))
            {
                var delta = Math.Round(v.FreeGb - bv.FreeGb, 1);
                if (Math.Abs(delta) >= 0.1)
                {
                    var sign = delta > 0 ? "+" : string.Empty;
                    volDeltas.Add($"{v.Drive} {bv.FreeGb:F1} -> {v.FreeGb:F1} ГБ ({sign}{delta:F1} ГБ)");
                }
            }
        }

        var remaining = before.Anomalies.ToList();
        var changed = new List<string>();
        var added = new List<string>();
        foreach (var current in after.Anomalies)
        {
            int index = remaining.FindIndex(previous => SameIssue(previous, current));
            if (index < 0)
            {
                added.Add($"{current.Category}: {current.Summary}");
                continue;
            }

            var previous = remaining[index];
            remaining.RemoveAt(index);
            if (previous.Severity != current.Severity || previous.Summary != current.Summary)
                changed.Add($"{current.Category}: [{previous.Severity}] {previous.Summary} -> [{current.Severity}] {current.Summary}");
        }
        var resolved = remaining.Select(a => $"{a.Category}: {a.Summary}").Order(StringComparer.Ordinal).ToList();
        added.Sort(StringComparer.Ordinal);

        return new SnapshotDiffReport(
            before.CapturedAtLocal,
            after.CapturedAtLocal,
            Diagnostics.Round(after.Cpu.ProcessorTimePct - before.Cpu.ProcessorTimePct, 1),
            Diagnostics.Round(after.Cpu.ProcessorUtilityPct - before.Cpu.ProcessorUtilityPct, 1),
            Math.Round(after.Memory.UsedGb - before.Memory.UsedGb, 2),
            after.ProcessCount - before.ProcessCount,
            volDeltas,
            resolved,
            added)
        { ChangedAnomalies = changed };
    }

    private static bool SameIssue(AnomalyItem previous, AnomalyItem current)
    {
        if (previous.Category != current.Category) return false;
        if (previous.Subject != null && current.Subject != null)
            return string.Equals(previous.Subject, current.Subject, StringComparison.OrdinalIgnoreCase);

        // Snapshots written before Subject only contain the formatted message.
        static string LegacySubject(AnomalyItem item) => item.Category switch
        {
            "DiskSpace" => item.Summary.Split(" свободно ", 2)[0],
            "DiskIO" => item.Summary.Split(": запись ", 2)[0],
            "Memory" when item.Summary.StartsWith("Мало свободной RAM:", StringComparison.Ordinal) => "machine",
            "Memory" or "ProcessWrite" => item.Summary.Split("): ", 2)[0],
            "CpuCounter" or "CpuSpinner" => "machine",
            _ => item.Summary
        };
        return string.Equals(LegacySubject(previous), LegacySubject(current), StringComparison.OrdinalIgnoreCase);
    }

    public static GpuSummary? ParseNvidiaSmiCsv(string stdout)
    {
        var line = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var parts = line.Split(',').Select(s => s.Trim()).ToArray();
        if (parts.Length < 7)
        {
            return null;
        }

        return new GpuSummary(
            parts[0],
            ParseDoublePrefix(parts[1]),
            ParseDoublePrefix(parts[2]),
            ParseDoublePrefix(parts[3]),
            ParseDoublePrefix(parts[4]),
            ParseDoublePrefix(parts[5]),
            ParseDoublePrefix(parts[6]));
    }

    private static LiveSample SampleLiveMetrics(int sampleSeconds) =>
        WindowsSampler.Sample(TimeSpan.FromSeconds(sampleSeconds), CancellationToken.None);

    private static List<VolumeSummary> CollectVolumes()
    {
        var list = new List<VolumeSummary>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var sizeGb = d.TotalSize / Gb;
            var freeGb = d.AvailableFreeSpace / Gb;
            var freePct = d.TotalSize > 0 ? d.AvailableFreeSpace * 100.0 / d.TotalSize : 0;
            list.Add(new VolumeSummary(
                d.Name.TrimEnd('\\'),
                d.VolumeLabel,
                Math.Round(sizeGb, 0),
                Math.Round(freeGb, 1),
                Math.Round(freePct, 1)));
        }

        return list;
    }

    private static GpuSummary? CollectGpu()
    {
        var run = ProcessRunner.Run(
            "nvidia-smi.exe",
            ["--query-gpu=name,temperature.gpu,power.draw,utilization.gpu,utilization.memory,memory.used,memory.total", "--format=csv,noheader"],
            timeoutMs: 3000);
        return run.ExitCode == 0 ? ParseNvidiaSmiCsv(run.StdOut) : null;
    }

    private static string ReadActivePowerScheme()
    {
        var run = ProcessRunner.Run("powercfg.exe", ["/getactivescheme"], timeoutMs: 3000);
        return run.ExitCode == 0 ? run.StdOut.Trim() : $"unavailable ({run.StdErr.Trim()})";
    }

    private static List<AnomalyItem> EvaluateDiskAnomalies(
        IReadOnlyList<VolumeSummary> volumes,
        IReadOnlyList<PhysicalDiskSummary> disks,
        MemorySummary memory,
        IReadOnlyList<ProcessLiveEntry> processes,
        SearchIndexerSummary search,
        FileMetric nvlog,
        IReadOnlyList<EventLogFileSummary> eventLogs)
    {
        var items = Diagnostics.EvaluateSnapshotAnomalies(
            new CpuSummary(0, 0, 0, Environment.ProcessorCount),
            memory,
            volumes,
            disks,
            processes);

        if (search.WaitingDocuments is >= 10_000)
        {
            items.Add(new AnomalyItem(AnomalySeverity.Warning, "SearchIndexer", $"Очередь индексации: {search.WaitingDocuments:F0} документов"));
        }

        if (search.WindowsDb.Exists && search.WindowsDb.SizeMb >= 512.0)
        {
            items.Add(new AnomalyItem(AnomalySeverity.Info, "SearchIndexer", $"База Windows.db: {search.WindowsDb.SizeMb:F0} МБ"));
        }

        if (nvlog.Exists && nvlog.SizeMb >= 18.0 && nvlog.LastWriteLocal is not null && (DateTimeOffset.Now - nvlog.LastWriteLocal.Value).TotalMinutes < 5)
        {
            items.Add(new AnomalyItem(AnomalySeverity.Critical, "NvidiaNvlog", $"nvlog.nvlgstg достиг {nvlog.SizeMb:F1} МБ и активно переписывается (риск write amplification)"));
        }

        foreach (var log in eventLogs.Where(l => l.SizeMb >= 3072.0))
        {
            items.Add(new AnomalyItem(AnomalySeverity.Warning, "EventLog", $"{log.LogName}: {log.SizeMb / 1024.0:F1} ГБ (лимит {log.MaxSizeMb / 1024.0:F1} ГБ)"));
        }

        return items;
    }

    internal static bool IsMonitoredDriver(string name) =>
        MonitoredDriverPatterns.Any(pattern => name.Contains(pattern, StringComparison.OrdinalIgnoreCase));

    private static bool IsMonitoredProcess(string name)
    {
        return MonitoredProcessPatterns.Any(pat => name.Contains(pat, StringComparison.OrdinalIgnoreCase));
    }

    private static double ParseDoublePrefix(string raw)
    {
        var m = DoubleRegex().Match(raw);
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : 0;
    }

    [GeneratedRegex(@"-?\d+(?:\.\d+)?")]
    private static partial Regex DoubleRegex();
}
