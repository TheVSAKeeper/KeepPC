using System.Diagnostics;
using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Windows;

public static class WindowsSampler
{
    private const double Mb = 1024d * 1024;
    private const double Gb = Mb * 1024;

    public static IEnumerable<LiveSample> Observe(TimeSpan period, CancellationToken token) =>
        Observe(period, token, "Network");

    public static LiveSample Sample(TimeSpan period, CancellationToken token)
    {
        using var samples = Observe(period, token, "NetworkSample").GetEnumerator();
        if (samples.MoveNext()) return samples.Current;
        throw new OperationCanceledException(token);
    }

    internal static void AddCounters(PdhSampler pdh)
    {
        pdh.Add("cpu_time", @"\Processor Information(_Total)\% Processor Time");
        pdh.Add("processors", @"\Processor Information(*)\% Processor Time");
        pdh.Add("cpu_util", @"\Processor Information(_Total)\% Processor Utility");
        pdh.Add("cpu_performance", @"\Processor Information(_Total)\% Processor Performance");
        pdh.Add("pool_paged", @"\Memory\Pool Paged Bytes");
        pdh.Add("pool_nonpaged", @"\Memory\Pool Nonpaged Bytes");
        pdh.Add("cache", @"\Memory\Cache Bytes");
        pdh.Add("disk_response", @"\PhysicalDisk(*)\Avg. Disk sec/Transfer");
        pdh.Add("gpu_shared", @"\GPU Adapter Memory(*)\Shared Usage");
        pdh.Add("mem_mod", @"\Memory\Modified Page List Bytes");
        pdh.Add("mem_pgw", @"\Memory\Page Writes/sec");
        pdh.Add("disk_read", @"\PhysicalDisk(*)\Disk Read Bytes/sec");
        pdh.Add("disk_write", @"\PhysicalDisk(*)\Disk Write Bytes/sec");
        pdh.Add("disk_queue", @"\PhysicalDisk(*)\Current Disk Queue Length");
        pdh.Add("disk_active", @"\PhysicalDisk(*)\% Disk Time");
        pdh.Add("net_rx", @"\Network Interface(*)\Bytes Received/sec");
        pdh.Add("net_tx", @"\Network Interface(*)\Bytes Sent/sec");
        pdh.Add("gpu_engine", @"\GPU Engine(*)\Utilization Percentage");
        pdh.Add("gpu_memory", @"\GPU Adapter Memory(*)\Dedicated Usage");
        pdh.Add("search_wait", @"\Search Gatherer Projects(1~SystemIndex)\Waiting Documents");
        pdh.Add("search_inprog", @"\Search Gatherer Projects(1~SystemIndex)\Documents in Progress");
    }

    internal static IEnumerable<LiveSample> Observe(TimeSpan period, CancellationToken token, string kind,
        ISamplerObserver? observer = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        token.ThrowIfCancellationRequested();
        var cores = Environment.ProcessorCount;
        using var inventory = new DeviceInventory(observer);
        using var pdh = new PdhSampler();
        AddCounters(pdh);

        using var capture = new NetworkCapture(kind);
        var traffic = new ProcessTraffic();
        inventory.Network.Read([]);
        pdh.Collect();
        var previousTime = capture.Begin();
        byte[]? buffer = null;
        var previous = CaptureProcessSnapshot(ref buffer);
        var current = new Dictionary<int, ProcessSnapshot>(previous.Count);
        while (!token.IsCancellationRequested)
        {
            var wait = period - Stopwatch.GetElapsedTime(previousTime);
            if (wait > TimeSpan.Zero && token.WaitHandle.WaitOne(wait))
            {
                yield break;
            }

            observer?.Begin(SamplerStage.Counters);
            pdh.Collect();
            var captured = DateTimeOffset.UtcNow;
            observer?.Begin(SamplerStage.NetworkEvents);
            var (timestamp, source, events) = capture.Cut(token);
            observer?.Begin(SamplerStage.ProcessSnapshot);
            ProcessAccounting.Read(ref buffer, previous, current, observer);
            observer?.Begin(SamplerStage.Devices);
            var sample = BuildSample(inventory, pdh, cores, previous, current, captured,
                Stopwatch.GetElapsedTime(previousTime, timestamp), traffic, source, events, observer);
            observer?.Begin(SamplerStage.None);
            if (token.IsCancellationRequested)
            {
                yield break;
            }

            previousTime = timestamp;
            (previous, current) = (current, previous);
            yield return sample;
        }
    }

    private static LiveSample BuildSample(DeviceInventory inventory, PdhSampler pdh, int cores, Dictionary<int, ProcessSnapshot> t1,
        Dictionary<int, ProcessSnapshot> t2, DateTimeOffset captured, TimeSpan elapsed, ProcessTraffic traffic,
        NetworkSource source, NetworkEvents events, ISamplerObserver? observer)
    {

        Dictionary<int, ProcessActivity> activities = new(t2.Count);

        var engines = pdh.ReadArray("gpu_engine");
        var devices = inventory.Describe(DeviceActivity.FromCounters(pdh.ReadArray("net_rx"), pdh.ReadArray("net_tx"),
            engines, pdh.ReadArray("gpu_memory")));
        var shared = pdh.ReadArray("gpu_shared");
        observer?.Begin(SamplerStage.Traffic);
        devices = devices with
        {
            Traffic = traffic.Update(source, events, elapsed.TotalSeconds, t1, t2, inventory.Network.Owners),
            Graphics = devices.Graphics.Select(g => g with
            {
                SharedMb = shared.TryGetValue(g.Id, out double bytes) ? Math.Round(bytes / Mb, 1) : null
            }).ToArray()
        };
        observer?.Begin(SamplerStage.Graphics);
        var gpu = ProcessGpu.Read(engines, devices);
        observer?.Begin(SamplerStage.Processes);
        var liveProcs = new List<ProcessLiveEntry>(t2.Count);
        double decay = Math.Exp(-elapsed.TotalSeconds / 120);
        foreach (int pid in t2.Keys)
        {
            ref var now = ref CollectionsMarshal.GetValueRefOrNullRef(t2, pid);
            var before = t1.GetValueOrDefault(pid);
            var rates = now.Counters.Since(before.Counters, cores);
            var activity = now.Accounting.Since(before.Accounting, now.Counters.Creation, elapsed.TotalSeconds);

            var parentPid = now.ParentPid;
            bool foundParent = t2.TryGetValue(parentPid, out var parent);
            var parentAlive = parentPid == 0 || (foundParent
                && (now.Counters.Creation == 0 || parent.Counters.Creation <= now.Counters.Creation));
            var parentName = parentPid == 0 || parentAlive && (parent.Counters.Creation <= 0 ||
                now.Counters.Creation <= 0 || pid == parentPid)
                ? string.Empty : parentAlive ? parent.Name : $"<DEAD:{parentPid}>";

            var power = now.Accounting.PowerSince(before.Accounting, elapsed.TotalSeconds);
            if (power is double cycles)
                now.Trend = cycles + ((before.Trend ?? cycles) - cycles) * decay;
            activities.Add(pid, new(now.Accounting.Suspended, power, now.Trend));
            liveProcs.Add(PublishProcess(pid, ref now, parentName, parentAlive, rates, activity.Disk,
                source == NetworkSource.Events ? null : activity.Network, traffic.Read(pid, before, now),
                gpu.GetValueOrDefault(pid), before.Published));
        }

        observer?.Begin(SamplerStage.Memory);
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
            Diagnostics.Round(pdh.ReadScalar("mem_mod") / Mb, 0),
            Diagnostics.Round(pdh.ReadScalar("mem_pgw"), 1),
            Diagnostics.Round(pdh.ReadScalar("pool_paged") / Mb, 1),
            Diagnostics.Round(pdh.ReadScalar("pool_nonpaged") / Mb, 1),
            Diagnostics.Round(pdh.ReadScalar("cache") / Mb, 1));

        observer?.Begin(SamplerStage.Processor);
        long start = observer == null ? 0 : Stopwatch.GetTimestamp();
        var temperature = CoreTemperature.Read();
        observer?.ProcessorTemperature(Stopwatch.GetElapsedTime(start));
        var cpu = new CpuSummary(
            Diagnostics.Round(pdh.ReadScalar("cpu_time"), 1),
            Diagnostics.Round(pdh.ReadScalar("cpu_util"), 1),
            CpuSummary.EstimateFrequencyMhz(inventory.NominalMhz, pdh.ReadScalar("cpu_performance", allowAbove100: true)),
            cores)
        {
            Processors = CpuSummary.ReadProcessors(pdh.ReadArray("processors")),
            Topology = inventory.Topology,
            CoreTempMaxC = temperature.Value,
            CoreTempLimitC = temperature.Limit,
            Threads = liveProcs.Sum(p => p.Threads),
            Handles = ProcessLiveEntry.CountHandles(liveProcs),
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64)
        };

        observer?.Begin(SamplerStage.Disks);
        var diskRead = pdh.ReadArray("disk_read");
        var diskWrite = pdh.ReadArray("disk_write");
        var diskQueue = pdh.ReadArray("disk_queue");
        var response = pdh.ReadArray("disk_response");
        var diskActive = pdh.ReadArray("disk_active");
        var diskNames = diskRead.Keys.Concat(diskWrite.Keys).Concat(diskQueue.Keys).Concat(diskActive.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => !n.Equals("_Total", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        inventory.RetainDisks(diskNames);

        var physicalDisks = diskNames.Select(n => new PhysicalDiskSummary(
            n,
            Diagnostics.Round(diskRead.TryGetValue(n, out var diskReadValue) ? diskReadValue / Mb : null, 2),
            Diagnostics.Round(diskWrite.TryGetValue(n, out var diskWriteValue) ? diskWriteValue / Mb : null, 2),
            Diagnostics.Round(diskQueue.TryGetValue(n, out var diskQueueValue) ? diskQueueValue : (double?)null, 1),
            Diagnostics.Round(diskActive.TryGetValue(n, out var diskActiveValue) ? diskActiveValue : (double?)null, 0),
            ResponseMs: response.TryGetValue(n, out var seconds) ? Math.Round(seconds * 1000, 2) : null)).Select(inventory.Describe).ToList();

        return new LiveSample(captured, elapsed, cpu, memory, physicalDisks.AsReadOnly(), liveProcs.AsReadOnly(), pdh.ReadScalar("search_wait"), pdh.ReadScalar("search_inprog"))
        {
            // All rows of a native snapshot share a timestamp. CPU and I/O deltas span these
            // snapshots, while disk and network use the capture interval above.
            ProcessCounterSeconds = (t2.Values.First().Counters.Timestamp - t1.Values.First().Counters.Timestamp)
                / (double)Stopwatch.Frequency,
            Activity = activities,
            Devices = devices
        };
    }

    internal static ProcessLiveEntry PublishProcess(int pid, ref ProcessSnapshot now, string parentName, bool parentAlive,
        (double? CpuPct, double? ReadKbs, double? WriteKbs) rates, double? disk, double? network,
        NetworkTraffic? traffic, ProcessGpu? gpu, ProcessLiveEntry? previous)
    {
        var (cpu, read, write) = rates;
        double workingSet = Math.Round(now.WorkingSetBytes / Mb, 1);
        double privateMemory = Math.Round(now.PrivateBytes / Mb, 1);
        double? totalRead = Diagnostics.Round(now.Counters.ReadBytes / Gb, 2);
        double? totalWrite = Diagnostics.Round(now.Counters.WriteBytes / Gb, 2);
        DateTimeOffset? started = now.Counters.Creation > 0 ? new(DateTime.FromFileTimeUtc(now.Counters.Creation)) : null;

        // GPU entries expose a mutable per-adapter dictionary. Keep it private to the sample.
        if (gpu == null && previous is { Gpu: null } && started != null && previous.StartedAtUtc == started &&
            previous.SessionId == now.SessionId && previous.Pid == pid && previous.Name == now.Name && previous.ParentPid == now.ParentPid &&
            previous.ParentAlive == parentAlive && previous.ParentName == parentName &&
            previous.CpuRate == cpu && previous.ReadRate == read && previous.WriteRate == write &&
            previous.WorkingSetMb == workingSet && previous.PrivateMemoryMb == privateMemory &&
            previous.Handles == now.Handles && previous.Threads == now.Threads &&
            previous.TotalReadGb == totalRead && previous.TotalWriteGb == totalWrite &&
            previous.DiskBytesPerSec == disk && previous.NetworkBitsPerSec == (traffic?.TotalBitsPerSec ?? network) &&
            previous.Traffic == traffic)
        {
            now.Published = previous;
            return previous;
        }

        var entry = new ProcessLiveEntry(pid, now.ParentPid, now.Name, parentName, parentAlive, cpu ?? 0, workingSet, privateMemory,
            now.Handles, now.Threads, read ?? 0, write ?? 0, totalRead, totalWrite)
        {
            DiskBytesPerSec = disk,
            NetworkBitsPerSec = network,
            Traffic = traffic,
            Gpu = gpu,
            StartedAtUtc = started,
            SessionId = now.SessionId,
            HasCpuRate = cpu.HasValue,
            HasReadRate = read.HasValue,
            HasWriteRate = write.HasValue
        };
        now.Published = gpu == null ? entry : null;
        return entry;
    }

    internal static Dictionary<int, ProcessSnapshot> CaptureProcessSnapshot(ref byte[]? buffer,
        Dictionary<int, ProcessSnapshot>? previous = null) => ProcessAccounting.Read(ref buffer, previous);
}
