using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KeepPC.Benchmarks.Probes;

internal sealed class ProbeTimeline(ProbeRun run, long initialIndex = 0) : IDisposable
{
    internal readonly record struct Collection(long Index, long HeapBytes, long FragmentedBytes)
    {
        public long ObjectBytes => HeapBytes - FragmentedBytes;
    }

    internal readonly record struct Point(double ElapsedSeconds, double CpuMs, long AllocatedBytes, long PrivateBytes,
        long WorkingSetBytes, int Handles, uint? GdiObjects, uint? UserObjects, long ManagedBytes, long? CommittedBytes,
        Collection? FullCollection, string? Activity, int? Gen0 = null, int? Gen1 = null, int? Gen2 = null, double? PauseMs = null,
        DateTime? AtUtc = null, double? SkewMs = null);

    private readonly StreamWriter _output = new(run.FileName("timeline.jsonl")) { AutoFlush = true };
    private int _points, _observed;
    private double _previous = -1;
    private long _peakPrivate, _peakWorkingSet;
    private long? _firstCommitted, _lastCommitted;
    private Collection? _firstFull, _lastFull;

    internal void Write(Point point)
    {
        ProbeRun.Require(point.ElapsedSeconds > _previous, "Нарушена последовательность точек.");
        _previous = point.ElapsedSeconds;
        _points++;
        _peakPrivate = Math.Max(_peakPrivate, point.PrivateBytes);
        _peakWorkingSet = Math.Max(_peakWorkingSet, point.WorkingSetBytes);
        _firstCommitted ??= point.CommittedBytes;
        _lastCommitted = point.CommittedBytes;
        // A collection stays current across samples. Count it once, excluding collections before this recording.
        if (point.FullCollection is { } current && current.Index > (_lastFull?.Index ?? initialIndex))
        {
            _firstFull ??= current;
            _lastFull = current;
            _observed++;
        }
        _output.WriteLine(JsonSerializer.Serialize(point with { FullCollection = _lastFull }));
    }

    public void Dispose()
    {
        _output.Dispose();
        run.Record("timeline", new
        {
            Points = _points,
            PeakPrivateBytes = _peakPrivate,
            PeakWorkingSetBytes = _peakWorkingSet,
            FirstCommittedBytes = _firstCommitted,
            LastCommittedBytes = _lastCommitted,
            ObservedFullCollections = _observed,
            FirstFull = _firstFull,
            LastFull = _lastFull
        });
    }

    private static Collection? LatestFull()
    {
        var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var background = GC.GetGCMemoryInfo(GCKind.Background);
        var info = blocking.Index > background.Index ? blocking : background;
        return info.Index == 0 ? null : new Collection(info.Index, info.HeapSizeBytes, info.FragmentedBytes);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetGuiResources(nint process, uint flags);

    internal static uint? Resources(Process process, uint flags)
    {
        uint count = GetGuiResources(process.Handle, flags);
        return count == 0 && Marshal.GetLastPInvokeError() != 0 ? null : count;
    }

    internal static async Task RecordAsync(ProbeRun run, Func<ProbeRun, Task> check)
    {
        using var output = new ProbeTimeline(run, LatestFull()?.Index ?? 0);
        using var process = Process.GetCurrentProcess();
        using var timer = new PeriodicTimer(MonitorFixture.Period);
        var elapsed = new ProcessTimer(process);

        void Record()
        {
            var cost = elapsed.Read();
            if (cost.ElapsedSeconds <= output._previous) return;
            var info = GC.GetGCMemoryInfo();
            output.Write(new(cost.ElapsedSeconds, cost.CpuMs, cost.AllocatedBytes, cost.PrivateBytes,
                process.WorkingSet64, process.HandleCount, Resources(process, 0), Resources(process, 1),
                GC.GetTotalMemory(forceFullCollection: false), info.Index == 0 ? null : info.TotalCommittedBytes,
                LatestFull(), run.Activity, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                GC.GetTotalPauseDuration().TotalMilliseconds, DateTime.UtcNow));
        }

        async Task PollAsync()
        {
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false)) Record();
        }

        Record();
        var polling = PollAsync();
        try { await check(run); }
        finally
        {
            timer.Dispose();
            await polling;
            Record();
        }
    }
}
