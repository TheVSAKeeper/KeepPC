using System.Diagnostics;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Windows;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class WindowsProbe
{
    internal static async Task RunAsync(ProbeRun run)
    {
        var stages = Enum.GetValues<SamplerStage>().Where(stage => stage != SamplerStage.None)
            .ToDictionary(stage => stage, _ => new List<double>());
        var packed = new List<double>();
        var sources = new Dictionary<NetworkSource, int>();
        var history = new ProcessHistory();
        long rows = 0, gpuRows = 0, stageBytes = 0, packBytes = 0;
        var current = SamplerStage.None;
        long started = 0, allocated = 0;
        void Begin(SamplerStage stage)
        {
            if (current != SamplerStage.None)
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                stageBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                stages[current].Add(elapsed);
            }
            current = stage;
            allocated = GC.GetAllocatedBytesForCurrentThread();
            started = Stopwatch.GetTimestamp();
        }

        await run.ObserveAsync("capture", () =>
        {
            foreach (var sample in ProbeMonitor.Observe(MonitorFixture.Period, CancellationToken.None, Begin).Take(run.Seconds))
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                var batch = history.Pack(sample.Processes);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                packBytes += GC.GetAllocatedBytesForCurrentThread() - before;
                packed.Add(elapsed);
                CheckRows(sample.Processes, batch);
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
        Require(packed.Count == run.Seconds && stages.Values.All(t => t.Count == packed.Count),
            "Не все этапы сбора были измерены.");
        foreach (var (stage, times) in stages) run.Timings("stage-" + stage, times.ToArray());
        run.Timings("pack", packed.ToArray());
        run.Record("totals", new { Rows = rows, GpuRows = gpuRows, Sources = sources, StageBytes = stageBytes, PackBytes = packBytes });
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
                Gpu = original.Gpu?.Busy == 0 ? restored.Gpu : original.Gpu,
                NetworkBitsPerSec = original.NetworkBitsPerSec
            };
            Require(restored.Gpu?.Busy == original.Gpu?.Busy && restored == expected,
                "Показания после упаковки не совпали с показаниями Windows.");
        }
    }
}
