using BenchmarkDotNet.Attributes;
using KeepPC.Core;
using KeepPC.Windows;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class ProcessEntryBenchmarks
{
    [Params(0, 20, 100)]
    public int ChangedPercent { get; set; }

    private readonly ProcessSnapshot[] _snapshots = Enumerable.Range(1, 580).Select(pid =>
        new ProcessSnapshot($"app-{pid}", 4, 8, 24, 32 << 20, 64 << 20,
            new(DateTime.UnixEpoch.ToFileTimeUtc() + pid, 1, 20, 1, 2), default)).ToArray();
    private bool _alternate;

    [GlobalSetup]
    public void Setup()
    {
        Publish();
        var previous = _snapshots.Select(s => s.Published).ToArray();
        Publish();
        if (_snapshots.Where((s, i) => !ReferenceEquals(s.Published, previous[i])).Count() != _snapshots.Length * ChangedPercent / 100)
            throw new InvalidOperationException("Unexpected number of changed process readings.");
    }

    [Benchmark]
    public void Publish()
    {
        _alternate = !_alternate;
        int changed = _alternate ? _snapshots.Length * ChangedPercent / 100 : 0;
        for (int i = 0; i < _snapshots.Length; i++)
        {
            ref var row = ref _snapshots[i];
            WindowsSampler.PublishProcess(i + 1, ref row, "System", true, (i < changed ? 1 : 0, 0, 0),
                0, null, NetworkTraffic.Idle, null, row.Published);
        }
    }
}
