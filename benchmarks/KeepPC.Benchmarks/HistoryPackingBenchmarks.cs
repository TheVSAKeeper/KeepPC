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
    private readonly ProcessLiveEntry[] _first = Entries();
    private ProcessLiveEntry[] _second = null!;
    private bool _alternate;

    internal static ProcessLiveEntry[] Entries() => Enumerable.Range(1, 330).Select(i =>
        new ProcessLiveEntry(i, 0, $"app-{i}", "", true, i / 1000d, i, i, 100, 4, i, i, 0, 0)
        {
            StartedAtUtc = DateTimeOffset.UnixEpoch,
            HasCpuRate = true,
            HasReadRate = true,
            HasWriteRate = true
        }).ToArray();

    [GlobalSetup]
    public void Setup()
    {
        _second = _first.Select((p, index) => p with
        {
            WorkingSetMb = p.WorkingSetMb + 1,
            CpuPct = index < _first.Length * ChangedPercent / 100 ? p.CpuPct + 0.1 : p.CpuPct
        }).ToArray();
        _history.Pack(_first);
        if (!_history.Pack(_second).Select(p => p.Restore()).SequenceEqual(_second))
            throw new InvalidOperationException("Incorrect process measurements.");
    }

    [Benchmark]
    public int Pack()
    {
        _alternate = !_alternate;
        return _history.Pack(_alternate ? _first : _second).Length;
    }
}
