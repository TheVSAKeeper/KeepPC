using System.Diagnostics;
using System.Numerics;
using KeepPC.Windows;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class CoreProbe
{
    internal static async Task RunAsync(ProbeRun run)
    {
        string kind = ProbeMonitor.NewTraceKind();
        using var stop = new CancellationTokenSource();
        var pending = ProcessorTrace.MeasureAsync(0, 0, stop.Token, kind);
        await stop.CancelAsync();
        try
        {
            var skipped = await pending;
            Require(skipped.Unavailable != null && skipped.Rows.Length == 0, "Отмена замера не сработала.");
            run.Unavailable(skipped.Unavailable!);
            return;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            run.Record("cancelled", true);
        }
        finally { ProbeMonitor.CheckReleased(kind); }

        await using var worker = new ProbeWorker("core");
        int core = int.Parse(await worker.ReadAsync());
        int[] targets = Environment.ProcessorCount > 1 ? [core, core == 0 ? 1 : 0] : [core];
        foreach (int target in targets)
        {
            var result = await ProcessorTrace.MeasureAsync(0, target, CancellationToken.None, kind);
            ProbeMonitor.CheckReleased(kind);
            if (result.Unavailable is { } reason)
            {
                run.Unavailable(reason);
                continue;
            }
            var row = result.Rows.SingleOrDefault(r => r.Pid == worker.Pid);
            Require(result.Number == target && (target == core
                ? row is { Milliseconds: > 0 } && row.Milliseconds <= result.Duration?.TotalMilliseconds
                : row == null), "Время процесса отнесено к неверному логическому процессору.");
            run.Record(target == core ? "measurement" : "other", new { Processor = target, Milliseconds = row?.Milliseconds });
        }
    }

    // Only the child changes affinity. Regular sleeps provide complete scheduling intervals.
    internal static async Task WorkAsync()
    {
        using var process = Process.GetCurrentProcess();
        int core = BitOperations.TrailingZeroCount((ulong)(nuint)process.ProcessorAffinity);
        process.ProcessorAffinity = (nint)(1UL << core);
        var stop = Task.Run(Console.ReadLine);
        Console.WriteLine(core);
        while (!stop.IsCompleted)
        {
            var start = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 2) Thread.SpinWait(100);
            Thread.Sleep(1);
        }
        await stop;
    }
}
