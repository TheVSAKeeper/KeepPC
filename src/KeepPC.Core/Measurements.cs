namespace KeepPC.Core;

public enum AnomalySeverity
{
    None = 0,
    Info = 1,
    Warning = 2,
    Critical = 3
}

public sealed record AnomalyItem(AnomalySeverity Severity, string Category, string Summary);

public sealed record CpuSummary(double? ProcessorTimePct, double? ProcessorUtilityPct, double? FrequencyMhz, int LogicalProcessors);

public sealed record MemorySummary(double TotalGb, double UsedGb, double FreeGb, double CommitTotalGb, double CommitUsedGb, double? ModifiedPageListMb, double? PageWritesPerSec);

public sealed record VolumeSummary(string Drive, string Label, double SizeGb, double FreeGb, double FreePct);

public sealed record PhysicalDiskSummary(string Name, double? ReadMbPerSec, double? WriteMbPerSec, double? QueueLength, double? ActivePct);

public sealed record ProcessLiveEntry(
    int Pid,
    int ParentPid,
    string Name,
    string ParentName,
    bool ParentAlive,
    double CpuPct,
    double WorkingSetMb,
    double PrivateMemoryMb,
    int Handles,
    int Threads,
    double ReadKbPerSec,
    double WriteKbPerSec,
    double TotalReadGb,
    double TotalWriteGb)
{
    public DateTimeOffset? StartedAtUtc { get; init; }
    public bool? HasCpuRate { get; init; }
    public bool? HasReadRate { get; init; }
    public bool? HasWriteRate { get; init; }
}
