using KeepPC.Cli.Collectors;
using KeepPC.Cli.Models;

var failures = new List<string>();
var passed = 0;

void Check(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"PASS: {name}");
    }
    else
    {
        failures.Add(name);
        Console.Error.WriteLine($"FAIL: {name}");
    }
}

// 1. ParseNvidiaSmiCsv
var gpu = SystemCollector.ParseNvidiaSmiCsv("NVIDIA GeForce RTX 4080 SUPER, 41.8, 15.7 W, 4 %, 1 %, 1323 MiB, 16376 MiB");
Check(gpu is not null && gpu.Name == "NVIDIA GeForce RTX 4080 SUPER" && Math.Abs(gpu.TempC - 41.8) < 0.01 && Math.Abs(gpu.PowerW - 15.7) < 0.01 && Math.Abs(gpu.VramUsedMb - 1323) < 0.01, "ParseNvidiaSmiCsv parses standard nvidia-smi row");
Check(SystemCollector.ParseNvidiaSmiCsv(string.Empty) is null, "ParseNvidiaSmiCsv returns null on empty output");

// 2. ParseWevtutilMaxSizeMb
Check(Math.Abs(SystemCollector.ParseWevtutilMaxSizeMb("enabled: true\n  maxSize: 4294967296\n") - 4096.0) < 0.1, "ParseWevtutilMaxSizeMb extracts 4 GiB limit");

// 3. ParseEventXmlBatch
var sampleXml = """
<Event><System><EventID>1</EventID></System><EventData><Data Name="Image">C:\Windows\System32\cmd.exe</Data></EventData></Event>
<Event><System><EventID>1</EventID></System><EventData><Data Name="Image">C:\Windows\System32\cmd.exe</Data></EventData></Event>
<Event><System><EventID>26</EventID></System><EventData><Data Name="Image">C:\Program Files\dotnet\dotnet.exe</Data></EventData></Event>
""";
var (evCount, topIds, topImgs) = SystemCollector.ParseEventXmlBatch(sampleXml);
Check(evCount == 3 && topIds[0].Key == "1" && topIds[0].Count == 2 && topImgs[0].Key == "cmd.exe" && topImgs[0].Count == 2, "ParseEventXmlBatch aggregates Event IDs and leaf image names");

// 4. EvaluateSnapshotAnomalies
var cpu = new CpuSummary(16, 91, 4201, 32);
var mem = new MemorySummary(64, 30, 34, 80, 45, 500, 0);
var vols = new[] { new VolumeSummary("C:", "Windows 11", 1582, 149.6, 9.5) };
var disks = new[] { new PhysicalDiskSummary("1 C:", 0.5, 120.0, 8, 100) };
var procs = new[]
{
    new ProcessLiveEntry(3416, 1, "NVDisplay.Container", "services", true, 1.0, 50, 60, 400, 12, 0, 40_000, 0.3, 1520.0),
    new ProcessLiveEntry(3848, 1, "WindowsTerminal", "explorer", true, 1.0, 1200, 5300, 2400, 150, 0, 0, 0, 0)
};
var anomalies = SystemCollector.EvaluateSnapshotAnomalies(cpu, mem, vols, disks, procs);
Check(anomalies.Any(a => a.Category == "DiskSpace" && a.Severity == AnomalySeverity.Critical), "Flags critical disk space < 10%");
Check(anomalies.Any(a => a.Category == "ProcessWrite" && a.Severity == AnomalySeverity.Critical), "Flags heavy SSD writer process");
Check(anomalies.Any(a => a.Category == "CpuCounter" && a.Severity == AnomalySeverity.Warning), "Flags ProcTime vs ProcUtil skew >= 35%");
Check(anomalies.Any(a => a.Category == "Memory" && a.Summary.Contains("WindowsTerminal")), "Flags PrivateMemory >> WorkingSet outlier");

// 5. ComputeDiff
var before = new SnapshotReport(DateTimeOffset.Now.AddMinutes(-5), 3, 450, cpu, mem, vols, disks, gpu, [], [], [], [], anomalies);
var afterCpu = new CpuSummary(12, 10, 4201, 32);
var afterVols = new[] { new VolumeSummary("C:", "Windows 11", 1582, 170.0, 10.7) };
var afterAnomalies = new[] { new AnomalyItem(AnomalySeverity.Warning, "DiskSpace", "Диск C: свободно 170.0 ГБ (10.7% < 15%)") };
var after = new SnapshotReport(DateTimeOffset.Now, 3, 410, afterCpu, mem, afterVols, [], gpu, [], [], [], [], afterAnomalies);
var diff = SystemCollector.ComputeDiff(before, after);
Check(diff.ProcessCountDelta == -40 && diff.ResolvedAnomalies.Count == anomalies.Count && diff.NewAnomalies.Count == 1 && diff.VolumeFreeDeltas.Count == 1, "ComputeDiff tracks process, volume and anomaly deltas");

Console.WriteLine($"Total: {passed} passed, {failures.Count} failed");
return failures.Count == 0 ? 0 : 1;
