using System.Runtime.CompilerServices;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class HistoryEvictionTests
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private sealed record TickRefs(
        int Tick,
        int ReusedGeneration,
        bool IsReusedStart,
        WeakReference<ProcessLiveEntry[]> Snapshot,
        WeakReference<Dictionary<int, ProcessActivity>> Activity,
        WeakReference<DeviceActivity> Devices,
        WeakReference<ProcessGpu> EphemeralGpu,
        WeakReference<NetworkTraffic> EphemeralTraffic,
        WeakReference<ProcessGpu> ReusedGpu,
        WeakReference<string> ReusedName);

    [Test]
    public async Task RollingWindowReleasesExpiredObjectsAcrossChangesAndPidReuse()
    {
        const int RetentionSeconds = 4;
        const int TotalTicks = 18;
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(RetentionSeconds), clock);
        var recorded = new List<TickRefs>(TotalTicks);
        WeakReference<ProcessGpu>? steadyGpu = null;
        WeakReference<NetworkTraffic>? steadyTraffic = null;

        for (int tick = 0; tick < TotalTicks; tick++)
        {
            clock.Seconds = tick;
            var refs = AppendTick(history, tick, ref steadyGpu, ref steadyTraffic);
            recorded.Add(refs);
            if (tick is not (7 or 13 or 17)) continue;

            await Assert.That(ValidateWindow(history, tick, RetentionSeconds, steadyGpu!, steadyTraffic!)).IsNull();
            CollectFull();
            string? error = CheckReachability(recorded, tick, RetentionSeconds, steadyGpu!, steadyTraffic!);
            GC.KeepAlive(history);
            await Assert.That(error).IsNull();
        }

        clock.Seconds = TotalTicks - 1 + RetentionSeconds;
        await Assert.That(DrainWindow(history)).IsTrue();
        CollectFull();
        string? drainError = CheckDrained(recorded, steadyGpu!, steadyTraffic!);
        GC.KeepAlive(history);
        await Assert.That(drainError).IsNull();
    }

    [Test]
    public async Task SharedBatchDoesNotExtendInlineBorrowPastOneStep()
    {
        var (steadyGpu, expiredGpu, retained) = PackThreeBatches();
        CollectFull();
        bool steadyAlive = steadyGpu.TryGetTarget(out _);
        bool expiredAlive = expiredGpu.TryGetTarget(out _);
        GC.KeepAlive(retained);
        await Assert.That(steadyAlive).IsTrue();
        await Assert.That(expiredAlive).IsFalse();
    }

    // Keep appended objects off the async test frame so GC checks real history ownership.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<ProcessGpu> Steady, WeakReference<ProcessGpu> Expired, ProcessBatch Retained) PackThreeBatches()
    {
        var history = new ProcessHistory();
        var steadyGpu = new ProcessGpu(10, "3D") { Adapters = new() { ["gpu0"] = 10 } };
        var expiredGpu = new ProcessGpu(55, "Copy") { Adapters = new() { ["gpu0"] = 55 } };
        var steady = Enumerable.Range(1, 8).Select(pid => Row(pid, "steady", DateTimeOffset.UnixEpoch, pid, 2, pid == 1 ? steadyGpu : null)).ToArray();
        var first = steady.Append(Row(99, "expired", DateTimeOffset.UnixEpoch, 30, 3, expiredGpu)).ToArray();
        var second = steady.Append(Row(99, "reused", DateTimeOffset.UnixEpoch.AddSeconds(1), 15, 3, new(22, "Copy"))).ToArray();

        // First batch is inline, second borrows it once, third must detach from the inline array.
        _ = history.Pack(first);
        _ = history.Pack(second);
        return (new(steadyGpu), new(expiredGpu), history.Pack(second));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TickRefs AppendTick(SampleHistory history, int tick,
        ref WeakReference<ProcessGpu>? steadyGpuRef, ref WeakReference<NetworkTraffic>? steadyTrafficRef)
    {
        // Create and root steady objects inside Append before exposing any weak reference.
        ProcessGpu steadyGpu;
        NetworkTraffic steadyTraffic;
        if (steadyGpuRef == null || steadyTrafficRef == null)
        {
            steadyGpu = new(10, "3D") { Adapters = new() { ["gpu0"] = 10 } };
            steadyTraffic = new(40, 60);
        }
        else if (!steadyGpuRef.TryGetTarget(out steadyGpu!) || !steadyTrafficRef.TryGetTarget(out steadyTraffic!))
        {
            throw new InvalidOperationException("Steady live references were collected while rooted in history.");
        }

        bool burst = tick % 6 == 0;
        int generation = tick / 2;
        var ephemeralGpu = new ProcessGpu(15 + tick, "Copy") { Adapters = new() { ["gpu0"] = 15 + tick } };
        var ephemeralTraffic = new NetworkTraffic(100 + tick, 200 + tick);
        var reusedGpu = new ProcessGpu(25 + tick, "3D") { Adapters = new() { ["gpu0"] = 25 + tick } };
        string reusedName = $"reused-pid-{generation}";

        var entries = new List<ProcessLiveEntry>(10)
        {
            Row(1, "steady", DateTimeOffset.UnixEpoch, 1.5, 4, steadyGpu, steadyTraffic)
        };
        for (int pid = 2; pid <= 6; pid++)
            entries.Add(Row(pid, $"worker-{pid}", DateTimeOffset.UnixEpoch, pid, burst ? tick + 2 : 2));
        entries.Add(Row(10, "mutating", DateTimeOffset.UnixEpoch, tick + 1, 3, ephemeralGpu, ephemeralTraffic));
        entries.Add(Row(20, reusedName, DateTimeOffset.UnixEpoch.AddSeconds(100 + generation), 2 + tick, 5, reusedGpu));
        entries.Add(Row(40, "churn", DateTimeOffset.UnixEpoch, tick * 2, 1 + (tick % 3)));
        if (tick % 2 == 0)
            entries.Add(Row(30, "ephemeral", DateTimeOffset.UnixEpoch.AddSeconds(300 + tick), 3 + tick, 2));

        var snapshot = entries.ToArray();
        var activity = new Dictionary<int, ProcessActivity> { [1] = new(false, tick, tick / 10d) };
        var devices = new DeviceActivity([], [new("gpu0", 15 + tick, null)]) { Traffic = new(NetworkSource.Events, new(tick, tick + 1)) };
        history.Append(new(DateTimeOffset.UnixEpoch.AddSeconds(tick), TimeSpan.FromSeconds(1),
            new(10 + tick, null, null, 8), new(32, 12, 20, 40, 12, null, null), [], snapshot, null, null)
        {
            Activity = activity,
            Devices = devices
        });

        steadyGpuRef ??= new(steadyGpu);
        steadyTrafficRef ??= new(steadyTraffic);
        return new(tick, generation, tick % 2 == 0, new(snapshot), new(activity), new(devices),
            new(ephemeralGpu), new(ephemeralTraffic), new(reusedGpu), new(reusedName));
    }

    private static ProcessLiveEntry Row(int pid, string name, DateTimeOffset startedAtUtc, double cpu, int threads,
        ProcessGpu? gpu = null, NetworkTraffic? traffic = null) =>
        new(pid, 0, name, "", true, cpu, 10.1, 20.2, 10, threads, 0, 0, 0, 0)
        {
            StartedAtUtc = startedAtUtc,
            Gpu = gpu,
            NetworkBitsPerSec = traffic?.TotalBitsPerSec,
            Traffic = traffic,
            HasCpuRate = true,
            HasReadRate = true,
            HasWriteRate = true
        };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ValidateWindow(SampleHistory history, int currentTick, int retentionSeconds,
        WeakReference<ProcessGpu> steadyGpuRef, WeakReference<NetworkTraffic> steadyTrafficRef)
    {
        if (!steadyGpuRef.TryGetTarget(out var steadyGpu) || !steadyTrafficRef.TryGetTarget(out var steadyTraffic))
            return "steady references lost before validation";

        int firstTick = Math.Max(0, currentTick - retentionSeconds + 1);
        int expectedCount = currentTick - firstTick + 1;
        var report = history.Read(new(0, 12, 0));
        if (report.Samples.Count != expectedCount)
            return $"expected {expectedCount} samples at tick {currentTick}, got {report.Samples.Count}";

        for (int i = 0; i < expectedCount; i++)
        {
            int tick = firstTick + i;
            var point = report.Samples[i];
            if (point.Sequence != tick + 1L) return $"expected sequence {tick + 1}, got {point.Sequence}";

            var steady = point.TopMemory.Single(p => p.Pid == 1);
            if (!ReferenceEquals(steady.Gpu, steadyGpu) || !ReferenceEquals(steady.Traffic, steadyTraffic))
                return $"steady references changed at tick {tick}";

            int generation = tick / 2;
            var reused = point.TopMemory.Single(p => p.Pid == 20);
            if (reused.StartedAtUtc != DateTimeOffset.UnixEpoch.AddSeconds(100 + generation)
                || reused.Name != $"reused-pid-{generation}"
                || reused.Gpu?.Busy != 25 + tick)
                return $"PID 20 drifted at tick {tick}";

            if (point.TopMemory.Any(p => p.Pid == 30) != (tick % 2 == 0))
                return $"PID 30 presence drifted at tick {tick}";
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool DrainWindow(SampleHistory history)
    {
        var empty = history.Read(new(0, 1, 0), latestOnly: true);
        return empty.Samples.Count == 0 && empty.LatestProcesses == null && empty.WindowActivity == null;
    }

    private static void CollectFull() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);

    private static string? CheckReachability(List<TickRefs> recorded, int currentTick, int retentionSeconds,
        WeakReference<ProcessGpu> steadyGpu, WeakReference<NetworkTraffic> steadyTraffic)
    {
        if (!steadyGpu.TryGetTarget(out _) || !steadyTraffic.TryGetTarget(out _))
            return $"steady live references released at tick {currentTick}";

        int evicted = currentTick - retentionSeconds;
        // One step past eviction accounts for ProcessBatch borrowing the preceding inline array once.
        int detached = evicted - 1;
        int oldestLive = Math.Max(0, evicted + 1);

        foreach (var item in recorded)
        {
            bool latest = item.Tick == currentTick;
            if (item.Snapshot.TryGetTarget(out _) != latest || item.Activity.TryGetTarget(out _) != latest)
                return $"snapshot or activity lifetime mismatch for tick {item.Tick} at tick {currentTick}";

            if (item.Tick <= evicted && item.Devices.TryGetTarget(out _))
                return $"devices retained for evicted tick {item.Tick} at tick {currentTick}";
            if (item.Tick >= oldestLive && !item.Devices.TryGetTarget(out _))
                return $"devices released for live tick {item.Tick} at tick {currentTick}";

            int generationLastTick = item.ReusedGeneration * 2 + 1;
            if (item.Tick <= detached)
            {
                if (item.EphemeralGpu.TryGetTarget(out _) || item.EphemeralTraffic.TryGetTarget(out _) || item.ReusedGpu.TryGetTarget(out _))
                    return $"expired counters retained for tick {item.Tick} at tick {currentTick}";
                if (item.IsReusedStart && generationLastTick <= detached && item.ReusedName.TryGetTarget(out _))
                    return $"expired PID 20 name retained for generation {item.ReusedGeneration} at tick {currentTick}";
            }
            else if (item.Tick >= oldestLive
                && (!item.EphemeralGpu.TryGetTarget(out _) || !item.EphemeralTraffic.TryGetTarget(out _) || !item.ReusedGpu.TryGetTarget(out _)))
            {
                return $"live counters released for tick {item.Tick} at tick {currentTick}";
            }

            if (item.IsReusedStart && generationLastTick >= oldestLive && !item.ReusedName.TryGetTarget(out _))
                return $"live PID 20 name released for generation {item.ReusedGeneration} at tick {currentTick}";
        }

        return null;
    }

    private static string? CheckDrained(List<TickRefs> recorded,
        WeakReference<ProcessGpu> steadyGpu, WeakReference<NetworkTraffic> steadyTraffic)
    {
        if (steadyGpu.TryGetTarget(out _) || steadyTraffic.TryGetTarget(out _))
            return "steady references remained after drain";

        foreach (var item in recorded)
        {
            if (item.Snapshot.TryGetTarget(out _) || item.Activity.TryGetTarget(out _) || item.Devices.TryGetTarget(out _)
                || item.EphemeralGpu.TryGetTarget(out _) || item.EphemeralTraffic.TryGetTarget(out _)
                || item.ReusedGpu.TryGetTarget(out _) || (item.IsReusedStart && item.ReusedName.TryGetTarget(out _)))
                return $"references remained for tick {item.Tick} after drain";
        }

        return null;
    }
}
