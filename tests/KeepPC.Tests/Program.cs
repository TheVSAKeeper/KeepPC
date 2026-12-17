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

var baseline = new ProcessCounters(123, 10, 100, 1024, 2048);
var current = new ProcessCounters(123, 10 + 2 * System.Diagnostics.Stopwatch.Frequency,
    100 + TimeSpan.TicksPerSecond, 5120, 3072);
Check(current.Since(baseline, 4) == (12.5, 2d, 0.5), "Rates use actual elapsed time and logical CPU count");
foreach (var prior in new[] { default, baseline with { Creation = 124 }, baseline with { Creation = 0 },
             baseline with { Timestamp = current.Timestamp }, baseline with { Timestamp = current.Timestamp + 1 } })
{
    Check(current.Since(prior, 4) == (null, null, null), $"Reject unrelated or unordered sample {prior}");
}
Check((current with { ReadBytes = null, WriteBytes = 1 }).Since(baseline, 4) == (12.5, null, null),
    "Missing and reset I/O counters preserve CPU");
Check((current with { CpuTicks = 1 }).Since(baseline, 4) == (null, 2d, 0.5),
    "Reset CPU counter preserves I/O");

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

// 6. NormalizeServiceImagePath
var winDir = @"C:\Windows";
Check(
    SystemCollector.NormalizeServiceImagePath(@"\??\C:\Program Files\AMD\RyzenMaster\bin\AMDRyzenMasterDriver.sys", winDir)
        .Equals(@"C:\Program Files\AMD\RyzenMaster\bin\AMDRyzenMasterDriver.sys", StringComparison.OrdinalIgnoreCase),
    "NormalizeServiceImagePath preserves spaces after NT prefix");
Check(
    SystemCollector.NormalizeServiceImagePath(@"""C:\Program Files\App\svc.exe"" --run", winDir)
        .Equals(@"C:\Program Files\App\svc.exe", StringComparison.OrdinalIgnoreCase),
    "NormalizeServiceImagePath strips quotes and arguments");
Check(
    SystemCollector.NormalizeServiceImagePath(@"system32\drivers\foo.sys", winDir)
        .Equals(@"C:\Windows\system32\drivers\foo.sys", StringComparison.OrdinalIgnoreCase),
    "NormalizeServiceImagePath resolves relative system32 driver path");
Check(
    SystemCollector.NormalizeServiceImagePath(@"\SystemRoot\System32\svchost.exe -k netsvcs", winDir)
        .Equals(@"C:\Windows\System32\svchost.exe", StringComparison.OrdinalIgnoreCase),
    "NormalizeServiceImagePath resolves SystemRoot prefix and strips arguments");

// 7. AnalyzeServicesAudit
var auditEntries = new[]
{
    new ServiceAuditEntry("Sysmon64", "Sysmon64", false, "Running", "Auto", @"C:\Windows\Sysmon64.exe", @"C:\Windows\Sysmon64.exe", true),
    new ServiceAuditEntry("SysmonDrv", "SysmonDrv", true, "Running", "Boot", @"C:\Windows\SysmonDrv.sys", @"C:\Windows\SysmonDrv.sys", true),
    new ServiceAuditEntry("EventLog", "EventLog", false, "Running", "Auto", @"C:\Windows\System32\svchost.exe -k LocalService", @"C:\Windows\System32\svchost.exe", true),
    new ServiceAuditEntry("OtherSvc", "OtherSvc", false, "Running", "Auto", @"C:\Windows\System32\svchost.exe -k netsvcs", @"C:\Windows\System32\svchost.exe", true),
    new ServiceAuditEntry("UpdaterA", "UpdaterA", false, "Stopped", "Auto", @"""C:\Program Files\Google\updater.exe"" --service=update", @"C:\Program Files\Google\updater.exe", true),
    new ServiceAuditEntry("UpdaterB", "UpdaterB", false, "Stopped", "Auto", @"""C:\Program Files\Google\updater.exe"" --service=update-internal", @"C:\Program Files\Google\updater.exe", true),
    new ServiceAuditEntry("BrokenSvc", "BrokenSvc", false, "Stopped", "Auto", @"C:\Missing\svc.exe", @"C:\Missing\svc.exe", false),
    new ServiceAuditEntry("AMDRyzenMasterDriverV26", "V26", true, "Stopped", "Auto", @"\??\C:\Program Files\AMD\AMDRyzenMasterDriver.sys", @"C:\Program Files\AMD\AMDRyzenMasterDriver.sys", true),
    new ServiceAuditEntry("AMDRyzenMasterDriverV31", "V31", true, "Running", "Auto", @"\??\C:\Program Files\AMD\AMDRyzenMasterDriver.sys", @"C:\Program Files\AMD\AMDRyzenMasterDriver.sys", true)
};
var svcAudit = SystemCollector.AnalyzeServicesAudit(auditEntries, new AuditPolicyStatus(1, 1));
Check(svcAudit.BrokenAutoPaths.Count == 1 && svcAudit.BrokenAutoPaths[0].Name == "BrokenSvc", "AnalyzeServicesAudit detects broken auto-start path");
Check(svcAudit.DuplicateAutoBinaries.Count == 1 && svcAudit.DuplicateAutoBinaries[0].ServiceNames.Count == 2, "AnalyzeServicesAudit detects duplicate driver binary without flagging svchost");
Check(!svcAudit.Anomalies.Any(a => a.Category == "KeepGuard"), "AnalyzeServicesAudit passes KeepGuard when core services and keys are active");

// 8. ParseStorageDisksJson + ParseVssShadowStorage + EvaluateStorageAnomalies
var storageJson = """
[
  {"Number":1,"FriendlyName":"Samsung 990 PRO","BusType":"NVMe","MediaType":"SSD","SizeGb":1863.0,"UnallocatedGb":279.5,"HealthStatus":"Healthy","WearPct":85,"TempC":62,"ReadErrorsUncorrected":0,"WriteErrorsUncorrected":0,"PowerOnHours":100}
]
""";
var parsedDisks = SystemCollector.ParseStorageDisksJson(storageJson);
var storageAnomalies = SystemCollector.EvaluateStorageAnomalies(parsedDisks);
Check(parsedDisks.Count == 1 && Math.Abs(parsedDisks[0].UnallocatedGb - 279.5) < 0.01 && parsedDisks[0].WearPct == 85, "ParseStorageDisksJson extracts disk health and unallocated space");
Check(storageAnomalies.Any(a => a.Category == "StorageWear") && storageAnomalies.Any(a => a.Category == "StorageTemp"), "EvaluateStorageAnomalies flags wear and temperature thresholds");

var vssOut = """
Shadow Copy Storage association
   For volume: (C:)\\?\Volume{abc}\
   Shadow Copy Storage volume: (C:)\\?\Volume{abc}\
   Used Shadow Copy Storage space: 0 bytes (0%)
   Allocated Shadow Copy Storage space: 0 bytes (0%)
   Maximum Shadow Copy Storage space: 31,6 GB (1%)
""";
var parsedVss = SystemCollector.ParseVssShadowStorage(vssOut);
Check(parsedVss.Count == 1 && parsedVss[0].Volume == "C:" && parsedVss[0].Maximum.Contains("31,6 GB"), "ParseVssShadowStorage parses volume and maximum quota");

// 9. ParseErrorEventXmlBatch
var errXml = """
<Event><System><Provider Name="Application Error"/><EventID>1000</EventID><Level>2</Level><TimeCreated SystemTime="2026-11-25T10:00:00Z"/></System><EventData><Data>agy.exe</Data></EventData></Event>
<Event><System><Provider Name="Application Error"/><EventID>1000</EventID><Level>1</Level><TimeCreated SystemTime="2026-11-25T11:00:00Z"/></System><EventData><Data>agy.exe</Data></EventData></Event>
<Event><System><Provider Name="Volsnap"/><EventID>36</EventID><Level>2</Level><TimeCreated SystemTime="2026-11-25T09:00:00Z"/></System><EventData><Data>C:</Data></EventData></Event>
""";
var (errSampled, errGroups) = SystemCollector.ParseErrorEventXmlBatch(errXml, 5);
Check(errSampled == 3 && errGroups.Count == 2 && errGroups[0].Provider == "Application Error" && errGroups[0].Count == 2 && errGroups[0].CriticalCount == 1 && errGroups[0].SampleDetail == "agy.exe", "ParseErrorEventXmlBatch aggregates provider, event ID, critical count and sample detail");

// 10. CollectSpace on isolated temp folder
var tempRoot = Path.Combine(Path.GetTempPath(), $"keeppc-space-test-{Guid.NewGuid():N}");
try
{
    var subA = Directory.CreateDirectory(Path.Combine(tempRoot, "ZBigDir"));
    var subB = Directory.CreateDirectory(Path.Combine(tempRoot, "ASmallDir"));
    File.WriteAllBytes(Path.Combine(subA.FullName, "a.bin"), new byte[64 * 1024]);
    File.WriteAllBytes(Path.Combine(subB.FullName, "b.bin"), new byte[4 * 1024]);
    var space = SystemCollector.CollectSpace(tempRoot, 5);
    Check(space.Directories.Count == 2 && space.Directories[0].Name == "ZBigDir" && space.Directories[1].Name == "ASmallDir", "CollectSpace ranks subdirectories by exact byte size");
}
finally
{
    if (Directory.Exists(tempRoot)) { Directory.Delete(tempRoot, recursive: true); }
}

Console.WriteLine($"Total: {passed} passed, {failures.Count} failed");
return failures.Count == 0 ? 0 : 1;
