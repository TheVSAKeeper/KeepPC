namespace KeepPC.Core;

public enum AnomalySeverity
{
    None = 0,
    Info = 1,
    Warning = 2,
    Critical = 3
}

public sealed record AnomalyItem(AnomalySeverity Severity, string Category, string Summary);

public sealed record CpuSummary(double? ProcessorTimePct, double? ProcessorUtilityPct, double? FrequencyMhz, int LogicalProcessors)
{
    public IReadOnlyList<ProcessorLoad> Processors { get; init; } = [];

    public static ProcessorLoad[] ReadProcessors(IReadOnlyDictionary<string, double> counters)
    {
        var loads = new List<ProcessorLoad>();
        foreach (var (key, value) in counters)
        {
            var parts = key.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int group) && int.TryParse(parts[1], out int number)
                && group >= 0 && number >= 0 && double.IsFinite(value))
                loads.Add(new(group, number, Math.Round(Math.Clamp(value, 0, 100), 1)));
        }
        return loads.OrderBy(p => p.Group).ThenBy(p => p.Number).ToArray();
    }
}

public sealed record ProcessorLoad(int Group, int Number, double BusyPct);

public sealed record MemorySummary(double TotalGb, double UsedGb, double FreeGb, double CommitTotalGb, double CommitUsedGb, double? ModifiedPageListMb, double? PageWritesPerSec);

public sealed record VolumeSummary(string Drive, string Label, double SizeGb, double FreeGb, double FreePct);

public sealed record PhysicalDiskSummary(string Name, double? ReadMbPerSec, double? WriteMbPerSec, double? QueueLength, double? ActivePct,
    string? MediaType = null, string? BusType = null);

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
