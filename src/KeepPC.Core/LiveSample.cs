namespace KeepPC.Core;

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
    public DeviceActivity Devices { get; init; } = new([], []);
}
