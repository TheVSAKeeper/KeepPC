using BenchmarkDotNet.Attributes;
using KeepPC.Windows;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class ProcessBenchmarks
{
    private byte[]? _buffer;
    private Dictionary<int, ProcessSnapshot> _previous = [];
    private Dictionary<int, ProcessSnapshot> _current = [];

    [Benchmark]
    public int CaptureProcessSnapshot() => WindowsSampler.CaptureProcessSnapshot(ref _buffer).Count;

    [Benchmark]
    public int RefreshProcessSnapshot()
    {
        ProcessAccounting.Read(ref _buffer, _previous, _current);
        (_previous, _current) = (_current, _previous);
        return _previous.Count;
    }
}
