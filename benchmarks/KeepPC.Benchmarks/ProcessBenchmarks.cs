using BenchmarkDotNet.Attributes;
using KeepPC.Windows;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class ProcessBenchmarks
{
    private byte[]? _buffer;

    [Benchmark]
    public int CaptureProcessSnapshot() => WindowsSampler.CaptureProcessSnapshot(ref _buffer).Count;
}
