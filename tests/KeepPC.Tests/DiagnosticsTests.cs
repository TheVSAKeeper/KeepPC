using KeepPC.Core;
using KeepPC.Cli.Collectors;
using KeepPC.Cli.Models;

namespace KeepPC.Tests;

public sealed class DiagnosticsTests
{
    [Test]
    [Arguments(null, 50d, false)]
    [Arguments(50d, null, false)]
    [Arguments(0d, 35d, true)]
    [Arguments(0d, 34.9d, false)]
    public async Task CpuSkew(double? time, double? utility, bool expected)
    {
        await Assert.That(Diagnostics.HasCpuSkew(new CpuSummary(time, utility, null, 8))).IsEqualTo(expected);
    }

    [Test]
    public async Task ProcessRates()
    {
        var baseline = new ProcessCounters(123, 10, 100, 1024, 2048);
        var current = new ProcessCounters(123, 10 + 2 * System.Diagnostics.Stopwatch.Frequency,
            100 + TimeSpan.TicksPerSecond, 5120, 3072);
        await Assert.That(current.Since(baseline, 4) == (12.5, 2d, 0.5)).IsTrue().Because("Rates use actual elapsed time and logical CPU count");
        foreach (var prior in new[] { default, baseline with { Creation = 124 }, baseline with { Creation = 0 },
                     baseline with { Timestamp = current.Timestamp }, baseline with { Timestamp = current.Timestamp + 1 } })
        {
            await Assert.That(current.Since(prior, 4) == (null, null, null)).IsTrue().Because($"Reject unrelated or unordered sample {prior}");
        }
        await Assert.That((current with { ReadBytes = null, WriteBytes = 1 }).Since(baseline, 4) == (12.5, null, null)).IsTrue().Because("Missing and reset I/O counters preserve CPU");
        await Assert.That((current with { CpuTicks = 1 }).Since(baseline, 4) == (null, 2d, 0.5)).IsTrue().Because("Reset CPU counter preserves I/O");
    }

    [Test]
    public async Task Gpu()
    {
        var gpu = SystemCollector.ParseNvidiaSmiCsv("NVIDIA GeForce RTX 4080 SUPER, 41.8, 15.7 W, 4 %, 1 %, 1323 MiB, 16376 MiB");
        await Assert.That(gpu is not null && gpu.Name == "NVIDIA GeForce RTX 4080 SUPER" && Math.Abs(gpu.TempC - 41.8) < 0.01 && Math.Abs(gpu.PowerW - 15.7) < 0.01 && Math.Abs(gpu.VramUsedMb - 1323) < 0.01).IsTrue().Because("ParseNvidiaSmiCsv parses standard nvidia-smi row");
        await Assert.That(SystemCollector.ParseNvidiaSmiCsv(string.Empty) is null).IsTrue().Because("ParseNvidiaSmiCsv returns null on empty output");
    }

    [Test]
    public async Task LogSize()
    {
        await Assert.That(Math.Abs(EventLogCollector.ParseWevtutilMaxSizeMb("enabled: true\n  maxSize: 4294967296\n") - 4096.0) < 0.1).IsTrue().Because("ParseWevtutilMaxSizeMb extracts 4 GiB limit");
    }

    [Test]
    public async Task EventCounts()
    {
        var sampleXml = """
        <Event><System><EventID>1</EventID></System><EventData><Data Name="Image">C:\Windows\System32\cmd.exe</Data></EventData></Event>
        <Event><System><EventID>1</EventID></System><EventData><Data Name="Image">C:\Windows\System32\cmd.exe</Data></EventData></Event>
        <Event><System><EventID>26</EventID></System><EventData><Data Name="Image">C:\Program Files\dotnet\dotnet.exe</Data></EventData></Event>
        """;
        var (evCount, topIds, topImgs) = EventLogCollector.ParseEventXmlBatch(sampleXml);
        await Assert.That(evCount == 3 && topIds[0].Key == "1" && topIds[0].Count == 2 && topImgs[0].Key == "cmd.exe" && topImgs[0].Count == 2).IsTrue().Because("ParseEventXmlBatch aggregates Event IDs and leaf image names");
    }

    [Test]
    [Arguments(2, "2,3,1,4,5")]
    [Arguments(6, "6,2,3,4,5")]
    public async Task ProcessWarningsKeepPriorityAndInputOrderForTies(int measured, string expectedWriters)
    {
        var rows = Enumerable.Range(1, 7).Select(pid =>
            new ProcessLiveEntry(pid, 0, "app", "", true, 12, 1024, 2048, 1, pid == 4 ? 9 : 8,
                0, pid == 6 ? 26_000 : 10_240, null, 50)
            {
                HasWriteRate = pid >= 2 && pid <= measured + 1,
                HasCpuRate = pid >= 4
            }).ToArray();
        var warnings = Diagnostics.EvaluateSnapshotAnomalies(new(0, 40, null, 8), new(16, 13, 3, 0, 0, null, null),
            [], [new("disk", null, null, 4, null), new("idle", null, double.NaN, null, null)], rows);

        await Assert.That(warnings.Select(a => a.Category).SequenceEqual(
            ["DiskIO", "ProcessWrite", "ProcessWrite", "ProcessWrite", "ProcessWrite", "ProcessWrite",
                "CpuCounter", "Memory", "Memory", "Memory", "CpuSpinner", "Memory"])).IsTrue();
        await Assert.That(warnings.Skip(1).Take(5).Select(a => a.Subject)
            .SequenceEqual(expectedWriters.Split(',').Select(pid => $"app/{pid}/"))).IsTrue();
        await Assert.That(warnings[1].Severity).IsEqualTo(measured == 6 ? AnomalySeverity.Critical : AnomalySeverity.Warning);
        await Assert.That(warnings.Skip(7).Take(3).Select(a => a.Subject).SequenceEqual(["app/1/", "app/2/", "app/3/"])).IsTrue();
        await Assert.That(warnings[10].Summary.EndsWith("app(5), app(6), app(7)", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task SnapshotAndDiff()
    {
        var cpu = new CpuSummary(16, 91, 4201, 32);
        var mem = new MemorySummary(64, 30, 34, 80, 45, 500, 0);
        var vols = new[] { new VolumeSummary("C:", "Windows 11", 1582, 149.6, 9.5) };
        var disks = new[] { new PhysicalDiskSummary("1 C:", 0.5, 120.0, 8, 100) };
        var procs = new[]
        {
            new ProcessLiveEntry(3416, 1, "NVDisplay.Container", "services", true, 1.0, 50, 60, 400, 12, 0, 40_000, 0.3, 1520.0),
            new ProcessLiveEntry(3848, 1, "WindowsTerminal", "explorer", true, 1.0, 1200, 5300, 2400, 150, 0, 0, 0, 0)
        };
        var anomalies = Diagnostics.EvaluateSnapshotAnomalies(cpu, mem, vols, disks, procs);
        await Assert.That(anomalies.Any(a => a.Category == "DiskSpace" && a.Severity == AnomalySeverity.Critical)).IsTrue().Because("Flags critical disk space < 10%");
        await Assert.That(anomalies.Any(a => a.Category == "ProcessWrite" && a.Severity == AnomalySeverity.Critical)).IsTrue().Because("Flags heavy SSD writer process");
        await Assert.That(anomalies.Any(a => a.Category == "CpuCounter" && a.Severity == AnomalySeverity.Warning)).IsTrue().Because("Flags ProcTime vs ProcUtil skew >= 35%");
        await Assert.That(anomalies.Any(a => a.Category == "Memory" && a.Summary.Contains("WindowsTerminal"))).IsTrue().Because("Flags PrivateMemory >> WorkingSet outlier");

        var before = new SnapshotReport(DateTimeOffset.Now.AddMinutes(-5), 3, 450, cpu, mem, vols, disks, null, [], [], [], [], anomalies);
        var afterCpu = new CpuSummary(12, 10, 4201, 32);
        var afterVols = new[] { new VolumeSummary("C:", "Windows 11", 1582, 170.0, 10.7) };
        var afterAnomalies = new[] { new AnomalyItem(AnomalySeverity.Warning, "DiskSpace", "Диск C: свободно 170.0 ГБ (10.7% < 15%)") };
        var after = new SnapshotReport(DateTimeOffset.Now, 3, 410, afterCpu, mem, afterVols, [], null, [], [], [], [], afterAnomalies);
        var diff = SystemCollector.ComputeDiff(before, after);
        await Assert.That(diff.ProcessCountDelta == -40 && diff.ResolvedAnomalies.Count == anomalies.Count - 1 && diff.NewAnomalies.Count == 0 && diff.ChangedAnomalies.Count == 1 && diff.VolumeFreeDeltas.Count == 1).IsTrue().Because("ComputeDiff tracks process, volume and anomaly deltas");
    }

    [Test]
    public async Task ServicePaths()
    {
        var winDir = @"C:\Windows";
        await Assert.That(
            ServiceAudit.NormalizeServiceImagePath(@"\??\C:\Program Files\AMD\RyzenMaster\bin\AMDRyzenMasterDriver.sys", winDir)
                .Equals(@"C:\Program Files\AMD\RyzenMaster\bin\AMDRyzenMasterDriver.sys", StringComparison.OrdinalIgnoreCase)).IsTrue().Because("NormalizeServiceImagePath preserves spaces after NT prefix");
        await Assert.That(
            ServiceAudit.NormalizeServiceImagePath(@"""C:\Program Files\App\svc.exe"" --run", winDir)
                .Equals(@"C:\Program Files\App\svc.exe", StringComparison.OrdinalIgnoreCase)).IsTrue().Because("NormalizeServiceImagePath strips quotes and arguments");
        await Assert.That(
            ServiceAudit.NormalizeServiceImagePath(@"system32\drivers\foo.sys", winDir)
                .Equals(@"C:\Windows\system32\drivers\foo.sys", StringComparison.OrdinalIgnoreCase)).IsTrue().Because("NormalizeServiceImagePath resolves relative system32 driver path");
        await Assert.That(
            ServiceAudit.NormalizeServiceImagePath(@"\SystemRoot\System32\svchost.exe -k netsvcs", winDir)
                .Equals(@"C:\Windows\System32\svchost.exe", StringComparison.OrdinalIgnoreCase)).IsTrue().Because("NormalizeServiceImagePath resolves SystemRoot prefix and strips arguments");
    }

    [Test]
    public async Task ServiceAuditNormalizesPathsAndChecksPolicy()
    {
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
        var svcAudit = ServiceAudit.AnalyzeServicesAudit(auditEntries, new AuditPolicyStatus(1, 1));
        await Assert.That(svcAudit.BrokenAutoPaths.Count == 1 && svcAudit.BrokenAutoPaths[0].Name == "BrokenSvc").IsTrue().Because("AnalyzeServicesAudit detects broken auto-start path");
        await Assert.That(svcAudit.DuplicateAutoBinaries.Count == 1 && svcAudit.DuplicateAutoBinaries[0].ServiceNames.Count == 2).IsTrue().Because("AnalyzeServicesAudit detects duplicate driver binary without flagging svchost");
        await Assert.That(!svcAudit.Anomalies.Any(a => a.Category == "KeepGuard")).IsTrue().Because("AnalyzeServicesAudit passes KeepGuard when core services and keys are active");
    }

    [Test]
    [Arguments("[]", true)]
    [Arguments("", false)]
    [Arguments("invalid", false)]
    [Arguments("null", false)]
    public async Task StorageAvailability(string json, bool available)
    {
        await Assert.That(StorageCollector.TryParseStorageDisks(json) is not null).IsEqualTo(available);
    }

    [Test]
    public async Task Storage()
    {
        var storageJson = """
        [
          {"Number":1,"FriendlyName":"Samsung 990 PRO","BusType":"NVMe","MediaType":"SSD","SizeGb":1863.0,"UnallocatedGb":279.5,"HealthStatus":"Healthy","WearPct":85,"TempC":62,"ReadErrorsUncorrected":0,"WriteErrorsUncorrected":0,"PowerOnHours":100}
        ]
        """;
        var parsedDisks = StorageCollector.TryParseStorageDisks(storageJson) ?? throw new InvalidDataException();
        var storageAnomalies = StorageCollector.EvaluateStorageAnomalies(parsedDisks);
        await Assert.That(parsedDisks.Count == 1 && Math.Abs(parsedDisks[0].UnallocatedGb - 279.5) < 0.01 && parsedDisks[0].WearPct == 85).IsTrue().Because("ParseStorageDisksJson extracts disk health and unallocated space");
        await Assert.That(storageAnomalies.Any(a => a.Category == "StorageWear") && storageAnomalies.Any(a => a.Category == "StorageTemp")).IsTrue().Because("EvaluateStorageAnomalies flags wear and temperature thresholds");

        var vssOut = """
        Shadow Copy Storage association
           For volume: (C:)\\?\Volume{abc}\
           Shadow Copy Storage volume: (C:)\\?\Volume{abc}\
           Used Shadow Copy Storage space: 0 bytes (0%)
           Allocated Shadow Copy Storage space: 0 bytes (0%)
           Maximum Shadow Copy Storage space: 31,6 GB (1%)
        """;
        var parsedVss = StorageCollector.ParseVssShadowStorage(vssOut);
        await Assert.That(parsedVss.Count == 1 && parsedVss[0].Volume == "C:" && parsedVss[0].Maximum.Contains("31,6 GB")).IsTrue().Because("ParseVssShadowStorage parses volume and maximum quota");
    }

    [Test]
    public async Task ErrorEvents()
    {
        var errXml = """
        <Event><System><Provider Name="Application Error"/><EventID>1000</EventID><Level>2</Level><TimeCreated SystemTime="2026-11-25T10:00:00Z"/></System><EventData><Data>agy.exe</Data></EventData></Event>
        <Event><System><Provider Name="Application Error"/><EventID>1000</EventID><Level>1</Level><TimeCreated SystemTime="2026-11-25T11:00:00Z"/></System><EventData><Data>agy.exe</Data></EventData></Event>
        <Event><System><Provider Name="Volsnap"/><EventID>36</EventID><Level>2</Level><TimeCreated SystemTime="2026-11-25T09:00:00Z"/></System><EventData><Data>C:</Data></EventData></Event>
        """;
        var (errSampled, errGroups) = EventLogCollector.ParseErrorEventXmlBatch(errXml, 5);
        await Assert.That(errSampled == 3 && errGroups.Count == 2 && errGroups[0].Provider == "Application Error" && errGroups[0].Count == 2 && errGroups[0].CriticalCount == 1 && errGroups[0].SampleDetail == "agy.exe").IsTrue().Because("ParseErrorEventXmlBatch aggregates provider, event ID, critical count and sample detail");
    }

    [Test]
    public async Task DirectorySizes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"keeppc-space-test-{Guid.NewGuid():N}");
        try
        {
            var subA = Directory.CreateDirectory(Path.Combine(tempRoot, "ZBigDir"));
            var subB = Directory.CreateDirectory(Path.Combine(tempRoot, "ASmallDir"));
            await File.WriteAllBytesAsync(Path.Combine(subA.FullName, "a.bin"), new byte[64 * 1024]);
            await File.WriteAllBytesAsync(Path.Combine(subB.FullName, "b.bin"), new byte[4 * 1024]);
            var space = StorageCollector.CollectSpace(tempRoot, 5);
            await Assert.That(space.Directories.Count == 2 && space.Directories[0].Name == "ZBigDir" && space.Directories[1].Name == "ASmallDir").IsTrue().Because("CollectSpace ranks subdirectories by exact byte size");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) { Directory.Delete(tempRoot, recursive: true); }
        }
    }
}
