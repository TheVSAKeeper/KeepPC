using System.Diagnostics;
using KeepPC.Core;

namespace KeepPC.Windows;

public static class WindowsSampler
{
    private const double Mb = 1024d * 1024;
    private const double Gb = Mb * 1024;

    public static IEnumerable<LiveSample> Observe(TimeSpan period, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        token.ThrowIfCancellationRequested();
        var cores = Environment.ProcessorCount;
        using var inventory = new DeviceInventory();
        using var pdh = new PdhSampler();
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

        pdh.Collect();
        var previousTime = Stopwatch.GetTimestamp();
        byte[]? buffer = null;
        var previous = CaptureProcessSnapshot(ref buffer);
        while (!token.IsCancellationRequested)
        {
            var wait = period - Stopwatch.GetElapsedTime(previousTime);
            if (wait > TimeSpan.Zero && token.WaitHandle.WaitOne(wait))
            {
                yield break;
            }

            pdh.Collect();
            var timestamp = Stopwatch.GetTimestamp();
            var captured = DateTimeOffset.UtcNow;
            var current = CaptureProcessSnapshot(ref buffer);
            var sample = BuildSample(inventory, pdh, cores, previous, current, captured,
                Stopwatch.GetElapsedTime(previousTime, timestamp));
            if (token.IsCancellationRequested)
            {
                yield break;
            }

            previousTime = timestamp;
            previous = current;
            yield return sample;
        }
    }

    private static LiveSample BuildSample(DeviceInventory inventory, PdhSampler pdh, int cores, Dictionary<int, RawProc> t1,
        Dictionary<int, RawProc> t2, DateTimeOffset captured, TimeSpan elapsed)
    {

        var parentMap = Win32.GetProcessParentMap();

        var engines = pdh.ReadArray("gpu_engine");
        var devices = inventory.Describe(DeviceActivity.FromCounters(pdh.ReadArray("net_rx"), pdh.ReadArray("net_tx"),
            engines, pdh.ReadArray("gpu_memory")));
        var shared = pdh.ReadArray("gpu_shared");
        devices = devices with
        {
            Graphics = devices.Graphics.Select(g => g with
            {
                SharedMb = shared.TryGetValue(g.Id, out double bytes) ? Math.Round(bytes / Mb, 1) : null
            }).ToArray()
        };
        var gpu = ProcessGpu.Read(engines, devices);
        var liveProcs = new List<ProcessLiveEntry>(t2.Count);
        foreach (var (pid, now) in t2)
        {
            var before = t1.GetValueOrDefault(pid);
            var rates = now.Counters.Since(before?.Counters ?? default, cores);
            var activity = now.Accounting.Since(before?.Accounting ?? default, now.Counters.Creation, elapsed.TotalSeconds);

            var parentPid = parentMap.TryGetValue(pid, out var pm) ? pm.ParentPid : 0;
            var parent = t2.GetValueOrDefault(parentPid);
            var parentAlive = parentPid == 0 || (parent != null
                && (now.Counters.Creation == 0 || parent.Counters.Creation <= now.Counters.Creation));
            var parentName = parentPid == 0 ? string.Empty : parentAlive ? parent!.Name : $"<DEAD:{parentPid}>";

            liveProcs.Add(new ProcessLiveEntry(
                pid,
                parentPid,
                now.Name,
                parentName,
                parentAlive,
                Math.Round(rates.CpuPct ?? 0, 1),
                Math.Round(now.WorkingSetBytes / Mb, 1),
                Math.Round(now.PrivateBytes / Mb, 1),
                now.Handles,
                pm.Threads,
                Math.Round(rates.ReadKbs ?? 0, 1),
                Math.Round(rates.WriteKbs ?? 0, 1),
                Math.Round((now.Counters.ReadBytes ?? 0) / Gb, 2),
                Math.Round((now.Counters.WriteBytes ?? 0) / Gb, 2))
            {
                DiskBytesPerSec = activity.Disk,
                NetworkBitsPerSec = activity.Network,
                Gpu = gpu.GetValueOrDefault(pid),
                StartedAtUtc = now.Counters.Creation > 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(now.Counters.Creation)) : null,
                HasCpuRate = rates.CpuPct.HasValue,
                HasReadRate = rates.ReadKbs.HasValue,
                HasWriteRate = rates.WriteKbs.HasValue
            });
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
            Diagnostics.Round(pdh.ReadScalar("mem_mod") / Mb, 0),
            Diagnostics.Round(pdh.ReadScalar("mem_pgw"), 1),
            Diagnostics.Round(pdh.ReadScalar("pool_paged") / Mb, 1),
            Diagnostics.Round(pdh.ReadScalar("pool_nonpaged") / Mb, 1),
            Diagnostics.Round(pdh.ReadScalar("cache") / Mb, 1));

        var cpu = new CpuSummary(
            Diagnostics.Round(pdh.ReadScalar("cpu_time"), 1),
            Diagnostics.Round(pdh.ReadScalar("cpu_util"), 1),
            CpuSummary.EstimateFrequencyMhz(inventory.NominalMhz, pdh.ReadScalar("cpu_performance", allowAbove100: true)),
            cores)
        {
            Processors = CpuSummary.ReadProcessors(pdh.ReadArray("processors")),
            Topology = inventory.Topology,
            CoreTempMaxC = CoreTemperature.Read(),
            Threads = liveProcs.Sum(p => p.Threads),
            Handles = ProcessLiveEntry.CountHandles(liveProcs),
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64)
        };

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
            Devices = devices
        };
    }

    internal sealed record RawProc(
        string Name,
        ProcessCounters Counters,
        long WorkingSetBytes,
        long PrivateBytes,
        int? Handles, ProcessAccounting Accounting);

    internal static Dictionary<int, RawProc> CaptureProcessSnapshot(ref byte[]? buffer)
    {
        var accounting = ProcessAccounting.Read(ref buffer);
        var dict = new Dictionary<int, RawProc>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var pid = p.Id;
                var hasIo = Win32.TryGetProcessCounters(pid, out var io, out var creation, out var cpuTicks);
                var counters = new ProcessCounters(creation, Stopwatch.GetTimestamp(), cpuTicks,
                    hasIo ? io.ReadTransferCount : null, hasIo ? io.WriteTransferCount : null);
                int? handles = null;
                try { handles = p.HandleCount; } catch { }

                dict[pid] = new RawProc(
                    p.ProcessName,
                    counters,
                    p.WorkingSet64,
                    p.PrivateMemorySize64,
                    handles, accounting.GetValueOrDefault(pid));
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
}
