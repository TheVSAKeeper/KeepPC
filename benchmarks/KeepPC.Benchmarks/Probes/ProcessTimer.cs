using System.Diagnostics;

namespace KeepPC.Benchmarks.Probes;

internal readonly record struct ProcessCost(double ElapsedSeconds, double CpuMs, long AllocatedBytes, long PrivateBytes)
{
    public double CpuMsPerSecond => CpuMs / ElapsedSeconds;
    public double AllocatedBytesPerSecond => AllocatedBytes / ElapsedSeconds;
}

internal readonly struct ProcessTimer(Process process)
{
    private readonly TimeSpan _cpu = process.TotalProcessorTime;
    private readonly long _allocated = GC.GetTotalAllocatedBytes(precise: true);
    private readonly long _start = Stopwatch.GetTimestamp();

    internal ProcessCost Read()
    {
        double elapsed = Stopwatch.GetElapsedTime(_start).TotalSeconds;
        long bytes = GC.GetTotalAllocatedBytes(precise: true) - _allocated;
        process.Refresh();
        return new(elapsed, (process.TotalProcessorTime - _cpu).TotalMilliseconds, bytes, process.PrivateMemorySize64);
    }
}
