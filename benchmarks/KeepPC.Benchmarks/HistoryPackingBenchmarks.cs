using BenchmarkDotNet.Attributes;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class HistoryPackingBenchmarks
{
    [Params(0, 20, 100)]
    public int ChangedPercent { get; set; }

    private readonly ProcessHistory _history = new();
    private ProcessLiveEntry[] _first = null!;
    private ProcessLiveEntry[] _second = null!;
    private bool _alternate;

    [GlobalSetup]
    public void Setup()
    {
        const int count = 330;
        (_first, _second) = MonitorFixture.PackingRows(count, count * ChangedPercent / 100);
        _history.Pack(_first);
        if (!_history.Pack(_second).Select(p => p.Restore()).SequenceEqual(_second))
            throw new InvalidOperationException("Incorrect process measurements.");
    }

    [Benchmark]
    public int Pack()
    {
        _alternate = !_alternate;
        return _history.Pack(_alternate ? _first : _second).Count;
    }
}
