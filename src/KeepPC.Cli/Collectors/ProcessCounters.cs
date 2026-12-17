using System.Diagnostics;

namespace KeepPC.Cli.Collectors;

public readonly record struct ProcessCounters(long Creation, long Timestamp, long CpuTicks,
    ulong? ReadBytes, ulong? WriteBytes)
{
    // The caller pairs samples by PID. Creation time distinguishes reused PIDs.
    public (double? CpuPct, double? ReadKbs, double? WriteKbs) Since(ProcessCounters previous, int cores)
    {
        if (Creation == 0 || Creation != previous.Creation || Timestamp <= previous.Timestamp)
        {
            return default;
        }

        double seconds = (Timestamp - previous.Timestamp) / (double)Stopwatch.Frequency;
        double? Rate(ulong? current, ulong? before) =>
            current >= before ? (current - before) / 1024d / seconds : null;

        return (CpuTicks >= previous.CpuTicks && cores > 0
                ? (CpuTicks - previous.CpuTicks) * 100d / TimeSpan.TicksPerSecond / seconds / cores : null,
            Rate(ReadBytes, previous.ReadBytes), Rate(WriteBytes, previous.WriteBytes));
    }
}
