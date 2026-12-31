using KeepPC.Core;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class WindowsProbe
{
    internal static async Task RunAsync(ProbeRun run)
    {
        var timings = new WindowsTimings();
        var packed = new List<double>();
        var sources = new Dictionary<NetworkSource, int>();
        var history = new ProcessHistory();
        var changes = new ProcessTransitions();
        long rows = 0, gpuRows = 0, packBytes = 0;

        await run.ObserveAsync("capture", () =>
        {
            foreach (var sample in ProbeMonitor.Observe(MonitorFixture.Period, CancellationToken.None, timings).Take(run.Seconds))
            {
                var timer = new ThreadTimer();
                var batch = history.Pack(sample.Processes);
                var cost = timer.Read();
                packBytes += cost.ThreadBytes;
                packed.Add(cost.ElapsedMs);
                timings.Capture(sample);
                CheckRows(sample.Processes, batch);
                changes.Observe(sample.Processes, batch);
                rows += batch.Count;
                gpuRows += sample.Processes.Count(p => p.Gpu != null);
                var source = sample.Devices.Traffic?.Source ?? NetworkSource.None;
                sources[source] = sources.GetValueOrDefault(source) + 1;
                if (packed.Count == 1) run.Record("devices", new
                {
                    CpuThreads = sample.Cpu.Processors.Count,
                    CpuTemperature = sample.Cpu.CoreTempMaxC.HasValue,
                    Graphics = sample.Devices.Graphics.Select(g => g.Limits).ToArray(),
                    Disks = sample.PhysicalDisks.Count,
                    DiskSensors = sample.PhysicalDisks.Count(d => d.TemperatureC.HasValue),
                    NetworkAdapters = sample.Devices.Network.Count
                });
            }
            return Task.CompletedTask;
        });
        timings.Save(run);
        run.Timings("pack", packed.ToArray());
        run.Record("transitions", changes);
        run.Record("totals", new { Rows = rows, GpuRows = gpuRows, Sources = sources, timings.StageBytes, PackBytes = packBytes });
    }

    private static void CheckRows(IReadOnlyList<ProcessLiveEntry> entries, ProcessBatch batch)
    {
        Require(batch.Count == entries.Count && entries.Any(p => p.Pid == Environment.ProcessId), "Неполный список процессов.");
        for (int i = 0; i < entries.Count; i++)
        {
            var original = entries[i];
            var restored = batch[i].Restore();
            // Idle GPU rows retain a measured zero, without the mutable per-adapter dictionary.
            var expected = original with
            {
                SessionId = 0,
                Gpu = original.Gpu?.Busy == 0 ? restored.Gpu : original.Gpu,
                NetworkBitsPerSec = original.NetworkBitsPerSec
            };
            Require(restored.Gpu?.Busy == original.Gpu?.Busy && restored == expected,
                "Показания после упаковки не совпали с показаниями Windows.");
        }
    }
}
