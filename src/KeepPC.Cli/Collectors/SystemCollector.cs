using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using KeepPC.Cli.Models;
using KeepPC.Cli.Native;
using Microsoft.Win32;

namespace KeepPC.Cli.Collectors;

public static partial class SystemCollector
{
    private const double Mb = 1024.0 * 1024.0;
    private const double Gb = 1024.0 * 1024.0 * 1024.0;
    private const double Kb = 1024.0;

    private static readonly string[] MonitoredDriverPatterns =
    [
        "winring", "inpout", "amd3d", "amdppm", "sysmondrv", "rtcore"
    ];

    private static readonly string[] MonitoredProcessPatterns =
    [
        "gcc", "fancontrol", "openrgb", "aoruslcd", "gvfps", "gvfvsdk", "gv.presentmon",
        "presentmon_x64", "fvcontainer", "nvdisplay.container", "nvcontainer", "hwinfo", "rtss"
    ];

    private static readonly string[] DefaultEventLogs =
    [
        "Microsoft-Windows-Sysmon/Operational",
        "Security",
        "System",
        "Application"
    ];

    public static SnapshotReport CollectSnapshot(int sampleSeconds = 3)
    {
        sampleSeconds = Math.Clamp(sampleSeconds, 1, 30);
        var sample = SampleLiveMetrics(sampleSeconds);
        var volumes = CollectVolumes();
        var gpu = CollectGpu();

        var topCpu = sample.Processes.OrderByDescending(p => p.CpuPct).Take(8).ToList();
        var topIo = sample.Processes
            .Where(p => p.ReadKbPerSec + p.WriteKbPerSec > 50)
            .OrderByDescending(p => p.ReadKbPerSec + p.WriteKbPerSec)
            .Take(8)
            .ToList();
        var topMem = sample.Processes.OrderByDescending(p => p.PrivateMemoryMb).Take(8).ToList();
        var topCumWrite = sample.Processes
            .Where(p => p.TotalWriteGb >= 1.0)
            .OrderByDescending(p => p.TotalWriteGb)
            .Take(8)
            .ToList();

        var anomalies = EvaluateSnapshotAnomalies(sample.Cpu, sample.Memory, volumes, sample.PhysicalDisks, sample.Processes);

        return new SnapshotReport(
            DateTimeOffset.Now,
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
            anomalies);
    }

    public static DiskReport CollectDisk(int sampleSeconds = 3)
    {
        sampleSeconds = Math.Clamp(sampleSeconds, 1, 30);
        var sample = SampleLiveMetrics(sampleSeconds);
        var volumes = CollectVolumes();

        var searchProc = sample.Processes.FirstOrDefault(p => p.Name.Equals("SearchIndexer", StringComparison.OrdinalIgnoreCase));
        var windowsDb = InspectFile(@"C:\ProgramData\Microsoft\Search\Data\Applications\Windows\Windows.db");
        var search = new SearchIndexerSummary(
            searchProc?.Pid,
            searchProc is null ? 0 : Math.Round(searchProc.TotalReadGb * 1024.0, 1),
            searchProc is null ? 0 : Math.Round(searchProc.TotalWriteGb * 1024.0, 1),
            sample.SearchWaitingDocuments,
            sample.SearchDocumentsInProgress,
            windowsDb);

        var nvlog = InspectFile(@"C:\ProgramData\NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg");
        var eventLogs = DefaultEventLogs.Select(CollectEventLogSummary).ToList();

        var topLiveIo = sample.Processes
            .Where(p => p.ReadKbPerSec + p.WriteKbPerSec > 50)
            .OrderByDescending(p => p.ReadKbPerSec + p.WriteKbPerSec)
            .Take(12)
            .ToList();
        var topCumWrite = sample.Processes
            .Where(p => p.TotalWriteGb >= 0.5)
            .OrderByDescending(p => p.TotalWriteGb)
            .Take(12)
            .ToList();

        var anomalies = EvaluateDiskAnomalies(volumes, sample.PhysicalDisks, sample.Memory, sample.Processes, search, nvlog, eventLogs);

        return new DiskReport(
            DateTimeOffset.Now,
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
        sampleSeconds = Math.Clamp(sampleSeconds, 1, 30);
        var sample = SampleLiveMetrics(sampleSeconds);
        var oneCorePct = 100.0 / Math.Max(1, sample.Cpu.LogicalProcessors);

        var groups = sample.Processes
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessGroupSummary(
                g.Key,
                g.Count(),
                Math.Round(g.Sum(x => x.WorkingSetMb), 0),
                Math.Round(g.Sum(x => x.PrivateMemoryMb), 0),
                g.Sum(x => x.Handles),
                g.Sum(x => x.Threads)))
            .OrderByDescending(g => g.SumPrivateMemoryMb)
            .Take(15)
            .ToList();

        var spinners = sample.Processes
            .Where(p => p.CpuPct >= oneCorePct * 0.85)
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
            .Where(p => !p.ParentAlive && p.ParentPid > 4 && !ignoredOrphanNames.Contains(p.Name) && (p.PrivateMemoryMb >= 20 || p.CpuPct >= 0.5 || IsMonitoredProcess(p.Name)))
            .OrderByDescending(p => p.PrivateMemoryMb)
            .Take(15)
            .ToList();

        return new ProcsReport(
            DateTimeOffset.Now,
            sample.Processes.Count,
            groups,
            spinners,
            highHandles,
            pmOutliers,
            orphans);
    }

    public static HardwareReport CollectHardware()
    {
        var sample = SampleLiveMetrics(2);
        var powerScheme = ReadActivePowerScheme();
        var gpu = CollectGpu();
        var drivers = Win32.EnumerateServices(driversOnly: true)
            .Where(d => MonitoredDriverPatterns.Any(pat => d.Name.Contains(pat, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new DriverStatus(d.Name, d.DisplayName, d.State, d.StartMode, d.Path))
            .ToList();

        var monProcs = sample.Processes
            .Where(p => IsMonitoredProcess(p.Name))
            .OrderByDescending(p => p.PrivateMemoryMb)
            .ToList();

        var anomalies = new List<AnomalyItem>();
        if (Math.Abs(sample.Cpu.ProcessorUtilityPct - sample.Cpu.ProcessorTimePct) >= 35)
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
            DateTimeOffset.Now,
            sample.Cpu,
            powerScheme,
            gpu,
            drivers,
            monProcs,
            anomalies);
    }

    public static StartupReport CollectStartup()
    {
        var regEntries = new List<StartupEntry>();
        ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU\\Run", regEntries);
        ReadRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKLM\\Run", regEntries);
        ReadRunKey(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM\\WOW6432\\Run", regEntries);

        var startupFolders = new List<StartupEntry>();
        var userStartup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        var commonStartup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        ReadStartupFolder(userStartup, "UserStartup", startupFolders);
        ReadStartupFolder(commonStartup, "CommonStartup", startupFolders);

        var tasks = CollectNonMicrosoftScheduledTasks();
        var autoDrivers = Win32.EnumerateServices(driversOnly: true)
            .Where(d => d.StartMode is "Auto" or "System" or "Boot" &&
                        MonitoredDriverPatterns.Any(pat => d.Name.Contains(pat, StringComparison.OrdinalIgnoreCase)))
            .Select(d => new DriverStatus(d.Name, d.DisplayName, d.State, d.StartMode, d.Path))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new StartupReport(DateTimeOffset.Now, regEntries, startupFolders, tasks, autoDrivers);
    }

    public static EventLogReport CollectEventLog(int windowMinutes = 5, int maxEventsPerLog = 500)
    {
        windowMinutes = Math.Clamp(windowMinutes, 1, 1440);
        var channels = new List<EventLogChannelDetail>();
        var targetLogs = new[] { "Microsoft-Windows-Sysmon/Operational", "Security" };

        foreach (var logName in targetLogs)
        {
            var fileSummary = CollectEventLogSummary(logName);
            var ms = (long)windowMinutes * 60_000L;
            var query = $"*[System[TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            var run = ProcessRunner.Run("wevtutil.exe", ["qe", logName, $"/q:{query}", $"/c:{maxEventsPerLog}", "/rd:true", "/f:xml"], timeoutMs: 8000);
            if (run.ExitCode != 0)
            {
                channels.Add(new EventLogChannelDetail(fileSummary, 0, windowMinutes, [], [], string.IsNullOrWhiteSpace(run.StdErr) ? $"exit {run.ExitCode}" : run.StdErr.Trim()));
                continue;
            }

            var (count, topIds, topImages) = ParseEventXmlBatch(run.StdOut);
            channels.Add(new EventLogChannelDetail(fileSummary, count, windowMinutes, topIds, topImages, null));
        }

        return new EventLogReport(DateTimeOffset.Now, channels);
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

        var beforeKeys = before.Anomalies.Select(a => $"{a.Category}: {a.Summary}").ToHashSet(StringComparer.Ordinal);
        var afterKeys = after.Anomalies.Select(a => $"{a.Category}: {a.Summary}").ToHashSet(StringComparer.Ordinal);
        var resolved = beforeKeys.Except(afterKeys).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var added = afterKeys.Except(beforeKeys).OrderBy(x => x, StringComparer.Ordinal).ToList();

        return new SnapshotDiffReport(
            before.CapturedAtLocal,
            after.CapturedAtLocal,
            Math.Round(after.Cpu.ProcessorTimePct - before.Cpu.ProcessorTimePct, 1),
            Math.Round(after.Cpu.ProcessorUtilityPct - before.Cpu.ProcessorUtilityPct, 1),
            Math.Round(after.Memory.UsedGb - before.Memory.UsedGb, 2),
            after.ProcessCount - before.ProcessCount,
            volDeltas,
            resolved,
            added);
    }

    public static List<AnomalyItem> EvaluateSnapshotAnomalies(
        CpuSummary cpu,
        MemorySummary memory,
        IReadOnlyList<VolumeSummary> volumes,
        IReadOnlyList<PhysicalDiskSummary> disks,
        IReadOnlyList<ProcessLiveEntry> processes)
    {
        var items = new List<AnomalyItem>();

        foreach (var v in volumes)
        {
            if (v.FreePct < 10.0)
            {
                items.Add(new AnomalyItem(AnomalySeverity.Critical, "DiskSpace", $"Диск {v.Drive} свободно {v.FreeGb:F1} ГБ ({v.FreePct:F1}% < 10%)"));
            }
            else if (v.FreePct < 15.0)
            {
                items.Add(new AnomalyItem(AnomalySeverity.Warning, "DiskSpace", $"Диск {v.Drive} свободно {v.FreeGb:F1} ГБ ({v.FreePct:F1}% < 15%)"));
            }
        }

        foreach (var d in disks.Where(d => d.WriteMbPerSec >= 30.0 || d.QueueLength >= 4.0))
        {
            items.Add(new AnomalyItem(
                d.WriteMbPerSec >= 80.0 ? AnomalySeverity.Critical : AnomalySeverity.Warning,
                "DiskIO",
                $"Диск {d.Name}: запись {d.WriteMbPerSec:F1} МБ/с, очередь {d.QueueLength:F0}"));
        }

        foreach (var p in processes.Where(p => p.TotalWriteGb >= 50.0 || p.WriteKbPerSec >= 10_240.0).OrderByDescending(p => p.WriteKbPerSec).Take(5))
        {
            items.Add(new AnomalyItem(
                p.TotalWriteGb >= 200.0 || p.WriteKbPerSec >= 25_600.0 ? AnomalySeverity.Critical : AnomalySeverity.Warning,
                "ProcessWrite",
                $"{p.Name} (PID {p.Pid}): текущая запись {p.WriteKbPerSec / 1024.0:F1} МБ/с, накоплено {p.TotalWriteGb:F1} ГБ"));
        }

        if (Math.Abs(cpu.ProcessorUtilityPct - cpu.ProcessorTimePct) >= 35.0)
        {
            items.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "CpuCounter",
                $"Перекос счётчиков ЦП: ProcTime={cpu.ProcessorTimePct:F0}% vs ProcUtil={cpu.ProcessorUtilityPct:F0}%"));
        }

        foreach (var p in processes.Where(p => p.PrivateMemoryMb >= 2048.0 && p.PrivateMemoryMb >= p.WorkingSetMb * 2.0).Take(3))
        {
            items.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "Memory",
                $"{p.Name} (PID {p.Pid}): PrivateMemory {p.PrivateMemoryMb:F0} МБ при WorkingSet {p.WorkingSetMb:F0} МБ"));
        }

        var oneCore = 100.0 / Math.Max(1, cpu.LogicalProcessors);
        var heavySpinners = processes.Where(p => p.CpuPct >= oneCore * 0.9 && p.Threads <= 8 && p.PrivateMemoryMb >= 512.0).ToList();
        if (heavySpinners.Count > 0)
        {
            items.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "CpuSpinner",
                $"Процессы с загрузкой ~1 ядра и >512 МБ RAM: {string.Join(", ", heavySpinners.Select(p => $"{p.Name}({p.Pid})"))}"));
        }

        if (memory.FreeGb < 4.0)
        {
            items.Add(new AnomalyItem(AnomalySeverity.Warning, "Memory", $"Мало свободной RAM: {memory.FreeGb:F1} ГБ из {memory.TotalGb:F1} ГБ"));
        }

        return items;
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

    public static double ParseWevtutilMaxSizeMb(string stdout)
    {
        var m = MaxSizeRegex().Match(stdout);
        if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes))
        {
            return Math.Round(bytes / Mb, 1);
        }

        return 0;
    }

    public static (int Count, IReadOnlyList<CountBucket> TopEventIds, IReadOnlyList<CountBucket> TopImages) ParseEventXmlBatch(string xmlOutput)
    {
        if (string.IsNullOrWhiteSpace(xmlOutput))
        {
            return (0, [], []);
        }

        var idCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var imageCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var wrapped = $"<Events>{xmlOutput}</Events>";
        var count = 0;

        try
        {
            var doc = XDocument.Parse(wrapped);
            foreach (var ev in doc.Root?.Elements() ?? [])
            {
                count++;
                var sys = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
                var evId = sys?.Elements().FirstOrDefault(e => e.Name.LocalName == "EventID")?.Value?.Trim();
                if (!string.IsNullOrEmpty(evId))
                {
                    idCounts[evId] = idCounts.GetValueOrDefault(evId) + 1;
                }

                var data = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "EventData");
                var img = data?.Elements()
                    .FirstOrDefault(e => e.Attribute("Name")?.Value is "Image" or "NewProcessName" or "SourceImage")
                    ?.Value?.Trim();
                if (!string.IsNullOrEmpty(img))
                {
                    var leaf = Path.GetFileName(img);
                    var key = string.IsNullOrEmpty(leaf) ? img : leaf;
                    imageCounts[key] = imageCounts.GetValueOrDefault(key) + 1;
                }
            }
        }
        catch
        {
            foreach (Match m in EventIdFallbackRegex().Matches(xmlOutput))
            {
                count++;
                var id = m.Groups[1].Value;
                idCounts[id] = idCounts.GetValueOrDefault(id) + 1;
            }
        }

        var topIds = idCounts.OrderByDescending(kv => kv.Value).Take(10).Select(kv => new CountBucket(kv.Key, kv.Value)).ToList();
        var topImgs = imageCounts.OrderByDescending(kv => kv.Value).Take(10).Select(kv => new CountBucket(kv.Key, kv.Value)).ToList();
        return (count, topIds, topImgs);
    }

    private sealed record LiveSample(
        CpuSummary Cpu,
        MemorySummary Memory,
        IReadOnlyList<PhysicalDiskSummary> PhysicalDisks,
        IReadOnlyList<ProcessLiveEntry> Processes,
        double? SearchWaitingDocuments,
        double? SearchDocumentsInProgress);

    private static LiveSample SampleLiveMetrics(int sampleSeconds)
    {
        var cores = Environment.ProcessorCount;
        using var pdh = new PdhSampler();
        pdh.Add("cpu_time", @"\Processor Information(_Total)\% Processor Time");
        pdh.Add("cpu_util", @"\Processor Information(_Total)\% Processor Utility");
        pdh.Add("cpu_freq", @"\Processor Information(_Total)\Processor Frequency");
        pdh.Add("mem_mod", @"\Memory\Modified Page List Bytes");
        pdh.Add("mem_pgw", @"\Memory\Page Writes/sec");
        pdh.Add("disk_read", @"\PhysicalDisk(*)\Disk Read Bytes/sec");
        pdh.Add("disk_write", @"\PhysicalDisk(*)\Disk Write Bytes/sec");
        pdh.Add("disk_queue", @"\PhysicalDisk(*)\Current Disk Queue Length");
        pdh.Add("disk_active", @"\PhysicalDisk(*)\% Disk Time");
        pdh.Add("search_wait", @"\Search Gatherer Projects(1~SystemIndex)\Waiting Documents");
        pdh.Add("search_inprog", @"\Search Gatherer Projects(1~SystemIndex)\Documents in Progress");

        pdh.Collect();
        var t1 = CaptureProcessSnapshot();
        var sw = Stopwatch.StartNew();
        Thread.Sleep(sampleSeconds * 1000);
        sw.Stop();
        var elapsedSec = Math.Max(0.2, sw.Elapsed.TotalSeconds);
        pdh.Collect();
        var t2 = CaptureProcessSnapshot();

        var parentMap = Win32.GetProcessParentMap();
        var alivePids = t2.Keys.ToHashSet();

        var liveProcs = new List<ProcessLiveEntry>(t2.Count);
        foreach (var (pid, now) in t2)
        {
            double cpuPct = 0;
            double readKbs = 0;
            double writeKbs = 0;
            if (t1.TryGetValue(pid, out var prev))
            {
                if (now.CpuSec >= 0 && prev.CpuSec >= 0)
                {
                    cpuPct = Math.Max(0, (now.CpuSec - prev.CpuSec) / elapsedSec / cores * 100.0);
                }

                if (now.HasIo && prev.HasIo)
                {
                    if (now.ReadBytes >= prev.ReadBytes)
                    {
                        readKbs = (now.ReadBytes - prev.ReadBytes) / elapsedSec / Kb;
                    }

                    if (now.WriteBytes >= prev.WriteBytes)
                    {
                        writeKbs = (now.WriteBytes - prev.WriteBytes) / elapsedSec / Kb;
                    }
                }
            }

            var parentPid = parentMap.TryGetValue(pid, out var pm) ? pm.ParentPid : 0;
            var parentAlive = parentPid == 0 || alivePids.Contains(parentPid);
            var parentName = parentAlive && t2.TryGetValue(parentPid, out var par)
                ? par.Name
                : parentPid == 0 ? string.Empty : $"<DEAD:{parentPid}>";

            liveProcs.Add(new ProcessLiveEntry(
                pid,
                parentPid,
                now.Name,
                parentName,
                parentAlive,
                Math.Round(cpuPct, 1),
                Math.Round(now.WorkingSetBytes / Mb, 1),
                Math.Round(now.PrivateBytes / Mb, 1),
                now.Handles,
                now.Threads,
                Math.Round(readKbs, 1),
                Math.Round(writeKbs, 1),
                Math.Round(now.ReadBytes / Gb, 2),
                Math.Round(now.WriteBytes / Gb, 2)));
        }

        var memStatus = Win32.GetMemoryStatus();
        var totalRam = memStatus.TotalPhys / Gb;
        var freeRam = memStatus.AvailPhys / Gb;
        var totalCommit = memStatus.TotalPageFile / Gb;
        var freeCommit = memStatus.AvailPageFile / Gb;
        var memory = new MemorySummary(
            Math.Round(totalRam, 1),
            Math.Round(totalRam - freeRam, 1),
            Math.Round(freeRam, 1),
            Math.Round(totalCommit, 1),
            Math.Round(totalCommit - freeCommit, 1),
            Math.Round((pdh.ReadScalar("mem_mod") ?? 0) / Mb, 0),
            Math.Round(pdh.ReadScalar("mem_pgw") ?? 0, 1));

        var cpu = new CpuSummary(
            Math.Round(pdh.ReadScalar("cpu_time") ?? 0, 1),
            Math.Round(pdh.ReadScalar("cpu_util") ?? 0, 1),
            Math.Round(pdh.ReadScalar("cpu_freq") ?? 0, 0),
            cores);

        var diskRead = pdh.ReadArray("disk_read");
        var diskWrite = pdh.ReadArray("disk_write");
        var diskQueue = pdh.ReadArray("disk_queue");
        var diskActive = pdh.ReadArray("disk_active");
        var diskNames = diskRead.Keys.Union(diskWrite.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(n => !n.Equals("_Total", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        var physicalDisks = diskNames.Select(n => new PhysicalDiskSummary(
            n,
            Math.Round(diskRead.GetValueOrDefault(n) / Mb, 2),
            Math.Round(diskWrite.GetValueOrDefault(n) / Mb, 2),
            Math.Round(diskQueue.GetValueOrDefault(n), 1),
            Math.Round(diskActive.GetValueOrDefault(n), 0))).ToList();

        return new LiveSample(cpu, memory, physicalDisks, liveProcs, pdh.ReadScalar("search_wait"), pdh.ReadScalar("search_inprog"));
    }

    private sealed record RawProc(
        string Name,
        double CpuSec,
        long WorkingSetBytes,
        long PrivateBytes,
        int Handles,
        int Threads,
        bool HasIo,
        ulong ReadBytes,
        ulong WriteBytes);

    private static Dictionary<int, RawProc> CaptureProcessSnapshot()
    {
        var dict = new Dictionary<int, RawProc>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var pid = p.Id;
                double cpu = -1;
                try { cpu = p.TotalProcessorTime.TotalSeconds; } catch { }
                var hasIo = Win32.TryGetProcessIo(pid, out var io);
                var threads = 0;
                try { threads = p.Threads.Count; } catch { }
                var handles = 0;
                try { handles = p.HandleCount; } catch { }

                dict[pid] = new RawProc(
                    p.ProcessName,
                    cpu,
                    p.WorkingSet64,
                    p.PrivateMemorySize64,
                    handles,
                    threads,
                    hasIo,
                    io.ReadTransferCount,
                    io.WriteTransferCount);
            }
            catch
            {
                // Process exited between enumeration and inspection.
            }
            finally
            {
                p.Dispose();
            }
        }

        return dict;
    }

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

    private static FileMetric InspectFile(string path)
    {
        if (!File.Exists(path))
        {
            return new FileMetric(path, false, 0, null);
        }

        var info = new FileInfo(path);
        return new FileMetric(path, true, Math.Round(info.Length / Mb, 2), new DateTimeOffset(info.LastWriteTime));
    }

    private static EventLogFileSummary CollectEventLogSummary(string logName)
    {
        var run = ProcessRunner.Run("wevtutil.exe", ["gl", logName], timeoutMs: 3000);
        var maxSizeMb = run.ExitCode == 0 ? ParseWevtutilMaxSizeMb(run.StdOut) : 0;
        var fileMatch = LogFileRegex().Match(run.StdOut);
        var rawPath = fileMatch.Success ? Environment.ExpandEnvironmentVariables(fileMatch.Groups[1].Value.Trim()) : string.Empty;
        var metric = string.IsNullOrEmpty(rawPath) ? new FileMetric(string.Empty, false, 0, null) : InspectFile(rawPath);
        return new EventLogFileSummary(logName, metric.Path, metric.SizeMb, maxSizeMb, metric.LastWriteLocal);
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
        var items = EvaluateSnapshotAnomalies(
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

    private static void ReadRunKey(RegistryKey root, string subKey, string label, List<StartupEntry> target)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            if (key is null)
            {
                return;
            }

            foreach (var name in key.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                var val = key.GetValue(name)?.ToString() ?? string.Empty;
                target.Add(new StartupEntry(label, name, val, "Enabled"));
            }
        }
        catch
        {
        }
    }

    private static void ReadStartupFolder(string folder, string label, List<StartupEntry> target)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            target.Add(new StartupEntry(label, name, file, "Enabled"));
        }
    }

    private static List<StartupEntry> CollectNonMicrosoftScheduledTasks()
    {
        var list = new List<StartupEntry>();
        var run = ProcessRunner.Run("schtasks.exe", ["/Query", "/FO", "CSV", "/V"], timeoutMs: 6000);
        if (run.ExitCode != 0)
        {
            return list;
        }

        var lines = run.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var cols = SplitCsvLine(lines[i]);
            if (cols.Count < 9)
            {
                continue;
            }

            var taskName = cols[1];
            if (taskName.Equals("TaskName", StringComparison.OrdinalIgnoreCase) ||
                taskName.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                !seen.Add(taskName))
            {
                continue;
            }

            var status = cols[3];
            var action = cols[8];
            list.Add(new StartupEntry("TaskScheduler", taskName, action, status));
        }

        return list.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> SplitCsvLine(string line)
    {
        var cols = new List<string>();
        var inQuotes = false;
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (line[i] == ',' && !inQuotes)
            {
                cols.Add(line[start..i].Trim().Trim('"'));
                start = i + 1;
            }
        }

        cols.Add(line[start..].Trim().Trim('"'));
        return cols;
    }

    private static bool IsMonitoredProcess(string name)
    {
        return MonitoredProcessPatterns.Any(pat => name.Contains(pat, StringComparison.OrdinalIgnoreCase));
    }

    private static double ParseDoublePrefix(string raw)
    {
        var m = DoubleRegex().Match(raw);
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : 0;
    }

    [GeneratedRegex(@"maxSize:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MaxSizeRegex();

    [GeneratedRegex(@"logFileName:\s*(.+)", RegexOptions.IgnoreCase)]
    private static partial Regex LogFileRegex();

    [GeneratedRegex(@"<EventID[^>]*>(\d+)</EventID>", RegexOptions.IgnoreCase)]
    private static partial Regex EventIdFallbackRegex();

    [GeneratedRegex(@"-?\d+(?:\.\d+)?")]
    private static partial Regex DoubleRegex();
}
