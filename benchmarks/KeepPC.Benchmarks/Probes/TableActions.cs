using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using KeepShell.Testing;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class TableActions
{
    private static readonly string[] Actions = ["wheel", "select", "sort", "refresh", "page"];
    private const int Warmup = 3;
    private const int Rounds = 24;
    private sealed record Step(int Round, bool Reverse, string Action, int Realized, DispatcherSample Timing,
        double? RenderingGapMs, double? ToRenderingMs)
    {
        public double InputWaitMs => Timing.InputMs - Timing.InputQueuedMs;
    }

    internal static async Task RunAsync(WindowHost host, int? monitor)
    {
        await using var display = monitor.HasValue ? new TableDisplay(host.Window, monitor.Value) : null;
        if (display != null) await host.ShowAsync("processes");
        var sequence = new TableSequence(host, 2 * (Rounds + Warmup));
        await sequence.PrepareAsync();
        var run = host.Run;
        var samples = new List<Step>();
        double[] baseline = [];
        if (display != null)
        {
            display.Start();
            long previous = await display.NextAsync();
            baseline = new double[32];
            for (int i = 0; i < baseline.Length; i++)
            {
                long next = await display.NextAsync();
                baseline[i] = Stopwatch.GetElapsedTime(previous, next).TotalMilliseconds;
                previous = next;
            }
        }

        foreach (bool reverse in new[] { false, true })
        {
            var order = reverse ? Actions.Reverse().ToArray() : Actions;
            for (int round = -Warmup; round < Rounds; round++)
            {
                foreach (string action in order)
                {
                    sequence.Prepare(action);
                    long before = display == null ? 0 : await display.NextAsync();
                    var rendering = display?.NextAsync();
                    long start = Stopwatch.GetTimestamp();
                    var timing = await DispatcherTiming.MeasureAsync(host.Window.Dispatcher, _ => sequence.Apply(action),
                        operation: action);
                    long next = rendering == null ? 0 : await rendering;
                    await host.SettleAsync();
                    int realized = sequence.Check(action);
                    Require(!timing.InputInsideHandler && timing.InputMs >= timing.InputQueuedMs,
                        "Задание очереди ввода выполнилось внутри обработчика.");
                    samples.Add(new(round, reverse, action, realized, timing,
                        display == null ? null : Stopwatch.GetElapsedTime(before, next).TotalMilliseconds,
                        display == null ? null : Stopwatch.GetElapsedTime(start, next).TotalMilliseconds));
                }
            }
        }

        if (display != null)
        {
            await display.FinishAsync();
            run.Timings("rendering-baseline", baseline.ToArray());
        }
        run.Record("actions", new
        {
            Count = samples.Count,
            WarmupRounds = Warmup,
            MeasuredRounds = Rounds,
            Orders = 2,
            Width = host.Window.ActualWidth,
            Height = host.Window.ActualHeight,
            host.Window.FontSize,
            Dpi = VisualTreeHelper.GetDpi(host.Window).PixelsPerInchX,
            RenderingTier = RenderCapability.Tier >> 16,
            BaselineMs = baseline
        });
        File.WriteAllLines(run.FileName("actions.jsonl"), samples.Select(s => JsonSerializer.Serialize(s)));
        foreach (var group in samples.Where(s => s.Round >= 0).GroupBy(s => s.Action))
        {
            string key = "action-" + group.Key;
            var bytes = group.Select(s => s.Timing.DispatcherAllocatedBytes).Order().ToArray();
            Require(bytes.Length == 2 * Rounds, "Получены не все замеры действия.");
            run.Record(key, new
            {
                MedianBytes = (bytes[bytes.Length / 2 - 1] + bytes[bytes.Length / 2]) / 2d,
                MaximumBytes = bytes[^1],
                WithGc = group.Count(s => s.Timing.GcAtEndMs > 0)
            });
            if (display == null) continue;
            run.Timings(key + "-handler", group.Select(s => s.Timing.HandlerMs).ToArray());
            run.Timings(key + "-input", group.Select(s => s.InputWaitMs).ToArray());
            run.Timings(key + "-idle", group.Select(s => s.Timing.WpfIdleMs).ToArray());
            run.Timings(key + "-rendering-gap", group.Select(s => s.RenderingGapMs!.Value).ToArray());
        }
    }
}
