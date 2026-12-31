namespace KeepPC.Core;

public enum AnomalySeverity
{
    None = 0,
    Info = 1,
    Warning = 2,
    Critical = 3
}

public sealed record AnomalyItem(AnomalySeverity Severity, string Category, string Summary)
{
    public string? Subject { get; init; }
}

public sealed record CpuTopology(int Cores, int Sockets, long L1Bytes, long L2Bytes, long L3Bytes)
{
    public IReadOnlyList<CoreAffinity> Groups { get; init; } = [];
}

public sealed record CoreAffinity(int Group, ulong Mask, int Core, long? L3Bytes, bool Stacked)
{
    public byte? EfficiencyClass { get; init; }
    public int? L3Group { get; init; }
    public bool? HasVCache { get; init; } = Stacked ? true : null;

    public bool Contains(int group, int number) => group == Group && (uint)number < 64 && (Mask & (1UL << number)) != 0;
}

public sealed record CpuSummary(double? ProcessorTimePct, double? ProcessorUtilityPct, double? FrequencyMhz, int LogicalProcessors)
{
    public double? CoreTempMaxC { get; init; }
    public double? CoreTempLimitC { get; init; }
    public CpuTopology? Topology { get; init; }
    public int? Threads { get; init; }
    public long? Handles { get; init; }
    public TimeSpan? Uptime { get; init; }
    public IReadOnlyList<ProcessorLoad> Processors { get; init; } = [];

    public static double? EstimateFrequencyMhz(int? nominalMhz, double? performancePct) =>
        nominalMhz is > 0 && performancePct is >= 0 and < double.PositiveInfinity
            ? Math.Round(nominalMhz.Value * (performancePct.Value / 100))
            : null;

    public static ProcessorLoad[] ReadProcessors(IReadOnlyDictionary<string, double> counters)
    {
        var loads = new List<ProcessorLoad>(counters.Count);
        foreach (var (key, value) in counters)
        {
            int comma = key.IndexOf(',');
            if (comma > 0 && int.TryParse(key.AsSpan(0, comma), out int group) && int.TryParse(key.AsSpan(comma + 1), out int number)
                && group >= 0 && number >= 0 && double.IsFinite(value))
                loads.Add(new(group, number, Math.Round(Math.Clamp(value, 0, 100), 1)));
        }
        return loads.OrderBy(p => p.Group).ThenBy(p => p.Number).ToArray();
    }
}

public sealed record ProcessorLoad(int Group, int Number, double BusyPct);

public sealed record MemorySummary(double TotalGb, double UsedGb, double FreeGb, double CommitTotalGb, double CommitUsedGb, double? ModifiedPageListMb, double? PageWritesPerSec,
    double? PagedPoolMb = null, double? NonpagedPoolMb = null, double? CacheMb = null);

public sealed record VolumeSummary(string Drive, string Label, double SizeGb, double FreeGb, double FreePct);

public sealed record PhysicalDiskSummary(string Name, double? ReadMbPerSec, double? WriteMbPerSec, double? QueueLength, double? ActivePct,
    string? MediaType = null, string? BusType = null, double? ResponseMs = null, long? CapacityBytes = null, double? TemperatureC = null)
{
    public double? TemperatureLimitC { get; init; }
}

public readonly record struct ProcessRateAvailability(bool? Cpu, bool? Read, bool? Write)
{
    public double? CpuRate(double value) => Cpu == true ? value : null;
    public double? ReadRate(double value) => Read == true ? value : null;
    public double? WriteRate(double value) => Write == true ? value : null;
    public double? IoRate(double read, double write) => ReadRate(read) + WriteRate(write);
}

public sealed record ProcessLiveEntry(
    int Pid,
    int ParentPid,
    string Name,
    string ParentName,
    bool ParentAlive,
    double CpuPct,
    double WorkingSetMb,
    double PrivateMemoryMb,
    int? Handles,
    int Threads,
    double ReadKbPerSec,
    double WriteKbPerSec,
    double? TotalReadGb,
    double? TotalWriteGb) : IProcessDiagnostics
{
    public static long? CountHandles(IEnumerable<ProcessLiveEntry> processes)
    {
        long total = 0;
        foreach (var process in processes)
        {
            if (process.Handles is not int count) return null;
            total += count;
        }
        return total;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public int SessionId { get; init; }
    public DateTimeOffset? StartedAtUtc { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProcessGpu? Gpu { get; init; }
    public double? DiskBytesPerSec { get; init; }
    public double? NetworkBitsPerSec { get => Traffic?.TotalBitsPerSec ?? field; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NetworkTraffic? Traffic { get; init; }
    public bool? HasCpuRate { get; init; }
    public bool? HasReadRate { get; init; }
    public bool? HasWriteRate { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ProcessRateAvailability Availability => new(HasCpuRate, HasReadRate, HasWriteRate);
    [System.Text.Json.Serialization.JsonIgnore]
    public double? CpuRate => Availability.CpuRate(CpuPct);
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ReadRate => Availability.ReadRate(ReadKbPerSec);
    [System.Text.Json.Serialization.JsonIgnore]
    public double? WriteRate => Availability.WriteRate(WriteKbPerSec);
    [System.Text.Json.Serialization.JsonIgnore]
    public double? IoRate => Availability.IoRate(ReadKbPerSec, WriteKbPerSec);
}

public sealed record ProcessGpu(double Busy, string Engine)
{
    public Dictionary<string, double> Adapters { get; init; } = [];

    public static Dictionary<int, ProcessGpu> Read(IReadOnlyDictionary<string, double> counters, DeviceActivity devices)
    {
        Dictionary<int, ProcessGpu> result = [];
        var adapters = devices.Graphics.Where(a => a.Hardware != false).Select(a => a.Id).ToArray();
        foreach (var (key, value) in counters)
        {
            int start = key.IndexOf("_luid_", StringComparison.Ordinal);
            int end = key.IndexOf("_eng_", StringComparison.Ordinal);
            int type = key.IndexOf("_engtype_", StringComparison.Ordinal);
            if (start <= 4 || end <= start || type <= end || !key.StartsWith("pid_", StringComparison.Ordinal)
                || !int.TryParse(key.AsSpan(4, start - 4), out int pid) || !double.IsFinite(value)) continue;
            var adapterId = key.AsSpan(start + 1, end - start - 1);
            int adapter = 0;
            while (adapter < adapters.Length && !adapterId.SequenceEqual(adapters[adapter])) adapter++;
            if (adapter == adapters.Length) continue;
            double busy = Math.Clamp(value, 0, 100);
            if (!result.TryGetValue(pid, out var process) || busy > process.Busy)
            {
                string engine = $"GPU {adapter} · {key.AsSpan(type + 9)}";
                process = process == null ? new(busy, engine) : process with { Busy = busy, Engine = engine };
                result[pid] = process;
            }
            var readings = process.Adapters;
            string id = adapters[adapter];
            if (!readings.TryGetValue(id, out double peak) || busy > peak) readings[id] = busy;
        }
        return result;
    }
}
