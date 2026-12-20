namespace KeepPC.Core;

public readonly record struct ProcessActivity(bool Suspended, double? Power, double? Trend);

public sealed record LiveSample(
    DateTimeOffset CapturedAtUtc,
    TimeSpan Elapsed,
    CpuSummary Cpu,
    MemorySummary Memory,
    IReadOnlyList<PhysicalDiskSummary> PhysicalDisks,
    IReadOnlyList<ProcessLiveEntry> Processes,
    double? SearchWaitingDocuments,
    double? SearchDocumentsInProgress)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<int, ProcessActivity>? Activity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ProcessCounterSeconds { get; init; }
    public DeviceActivity Devices { get; init; } = new([], []);
}
