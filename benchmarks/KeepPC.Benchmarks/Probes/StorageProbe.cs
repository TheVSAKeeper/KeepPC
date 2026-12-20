using System.Runtime.CompilerServices;
using KeepPC.Core;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class StorageProbe
{
    private const int Samples = 3600;

    internal static Task RunAsync(ProbeRun run)
    {
        run.Record("layout", new
        {
            MeasurementBytes = Unsafe.SizeOf<ProcessMeasurements>(),
            RowBytes = Unsafe.SizeOf<StoredProcess>(),
            ReferenceBytes = IntPtr.Size,
            ServerGc = System.Runtime.GCSettings.IsServerGC
        });

        foreach (int count in new[] { 330, 520 })
            foreach (int percent in new[] { 0, 3, 20, 76, 77, 100 })
                Study(run, $"p{count}-cpu{percent}", count, count * percent / 100);
        Study(run, "mixed", 330, 11, 8);
        Study(run, "overlap", 330, 66, 66);
        Study(run, "fraction", 330, 11, exactMemory: 0.125);
        Study(run, "large", 330, 0, exactMemory: int.MaxValue / 10d + 0.1);
        return Task.CompletedTask;
    }

    private static void Study(ProbeRun run, string name, int count, int changed, int reading = 0, double? exactMemory = null)
    {
        var (first, second) = MonitorFixture.PackingRows(count, changed, reading);
        if (exactMemory != null) second[^1] = second[^1] with { PrivateMemoryMb = exactMemory.Value };
        ProcessLiveEntry[] Rows(int tick) => tick % 2 == 1 ? first : second;
        LiveSample Frame(int tick) => MonitorFixture.Sample(tick, Rows(tick));
        var clock = new HistoryClock();
        var append = new ThreadCost();
        var read = new ThreadCost();
        long retained = HistoryFootprint.Measure(() =>
        {
            var history = new SampleHistory(MonitorFixture.Period, TimeSpan.FromHours(1), clock);
            var timer = new ThreadTimer();
            clock.Advance(history, Samples, Frame);
            append = timer.Read();
            timer = new ThreadTimer();
            var recent = history.Read(new HistoryQuery(60, 3, 0));
            read = timer.Read();
            Require(recent.Samples.Count == 60 && recent.LastSequence == Samples, "Сместилось окно чтения.");
            // The first shared batch may borrow storage for one step. Read both sides of that transition.
            foreach (int tick in new[] { 1, 2, 3, Samples - 1, Samples })
            {
                var query = new ProcessQuery(ProcessMetric.Cpu).At(recent.SampleKey(tick));
                var point = history.ReadProcesses(query, CancellationToken.None);
                Require(point?.Snapshot?.SequenceEqual(Rows(tick)) == true, $"Не совпали показания {name}, замер {tick}.");
            }
            return history;
        });
        run.Record(name, new
        {
            Samples,
            Processes = count,
            CpuChanged = changed,
            ReadChanged = reading,
            Append = append,
            ReadMinute = read,
            RetainedManagedBytes = retained,
            BytesPerRow = (double)retained / (Samples * count)
        });
    }
}
