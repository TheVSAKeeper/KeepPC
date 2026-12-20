using KeepPC.Windows;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class PdhProbe
{
    internal static async Task RunAsync(ProbeRun run)
    {
        using var sampler = new PdhSampler();
        WindowsSampler.AddCounters(sampler);
        string[] names = ["processors", "gpu_engine", "gpu_memory", "disk_read", "net_rx"];
        var counters = names.Select(name => new Counter(name)).ToArray();
        sampler.Collect();
        // Fill both dictionaries before comparing allocation costs on the next read.
        for (int step = -2; step < run.Seconds; step++)
        {
            await Task.Delay(MonitorFixture.Period);
            sampler.Collect();
            foreach (var counter in counters) counter.Check(sampler, step >= 0);
        }
        foreach (var counter in counters) counter.Report(run);
    }

    private sealed class Counter(string key)
    {
        private IReadOnlyDictionary<string, double>? _previous;
        private Dictionary<string, double>? _reference;
        private long _rows, _freshBytes, _cachedBytes;
        private int _samples;

        internal void Check(PdhSampler sampler, bool measure)
        {
            var buffer = sampler.ReadBuffer(key);
            var timer = new ThreadTimer();
            var fresh = buffer.Parse();
            long freshBytes = timer.Read().ThreadBytes;
            timer = new();
            var actual = sampler.Decode(buffer);
            long cachedBytes = timer.Read().ThreadBytes;
            Require(actual.SequenceEqual(fresh), $"Значения PDH с повторным использованием буфера различаются ({key}).");
            Require(_previous == null || _previous.SequenceEqual(_reference!), $"Перезаписан предыдущий замер PDH ({key}).");
            _previous = actual;
            _reference = fresh;
            if (!measure || buffer.IsEmpty) return;
            _samples++;
            _rows += actual.Count;
            _freshBytes += freshBytes;
            _cachedBytes += cachedBytes;
        }

        internal void Report(ProbeRun run)
        {
            if (_samples != run.Seconds || _rows == 0) run.Unavailable($"Получены не все показания PDH ({key}).");
            run.Record(key, new { Samples = _samples, Rows = _rows, FreshBytes = _freshBytes, CachedBytes = _cachedBytes });
        }
    }
}
