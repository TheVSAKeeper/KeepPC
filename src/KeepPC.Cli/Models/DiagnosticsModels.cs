namespace KeepPC.Cli.Models;

public enum AnomalySeverity
{
    None = 0,
    Info = 1,
    Warning = 2,
    Critical = 3
}

public sealed record AnomalyItem(AnomalySeverity Severity, string Category, string Summary);

public sealed record CpuSummary(double ProcessorTimePct, double ProcessorUtilityPct, double FrequencyMhz, int LogicalProcessors);

public sealed record MemorySummary(double TotalGb, double UsedGb, double FreeGb, double CommitTotalGb, double CommitUsedGb, double ModifiedPageListMb, double PageWritesPerSec);

public sealed record VolumeSummary(string Drive, string Label, double SizeGb, double FreeGb, double FreePct);

public sealed record PhysicalDiskSummary(string Name, double ReadMbPerSec, double WriteMbPerSec, double QueueLength, double ActivePct);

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

public sealed record GpuSummary(string Name, double TempC, double PowerW, double UtilizationPct, double MemoryUtilPct, double VramUsedMb, double VramTotalMb);

public sealed record FileMetric(string Path, bool Exists, double SizeMb, DateTimeOffset? LastWriteLocal);

public sealed record EventLogFileSummary(string LogName, string FilePath, double SizeMb, double MaxSizeMb, DateTimeOffset? LastWriteLocal);

public sealed record SearchIndexerSummary(int? Pid, double TotalReadMb, double TotalWriteMb, double? WaitingDocuments, double? DocumentsInProgress, FileMetric WindowsDb);

public sealed record SnapshotReport(
    DateTimeOffset CapturedAtLocal,
    int SampleSeconds,
    int ProcessCount,
    CpuSummary Cpu,
    MemorySummary Memory,
    IReadOnlyList<VolumeSummary> Volumes,
    IReadOnlyList<PhysicalDiskSummary> PhysicalDisks,
    GpuSummary? Gpu,
    IReadOnlyList<ProcessLiveEntry> TopCpu,
    IReadOnlyList<ProcessLiveEntry> TopIo,
    IReadOnlyList<ProcessLiveEntry> TopMemory,
    IReadOnlyList<ProcessLiveEntry> TopCumulativeWrite,
    IReadOnlyList<AnomalyItem> Anomalies);

public sealed record DiskReport(
    DateTimeOffset CapturedAtLocal,
    IReadOnlyList<VolumeSummary> Volumes,
    IReadOnlyList<PhysicalDiskSummary> PhysicalDisks,
    double ModifiedPageListMb,
    double PageWritesPerSec,
    IReadOnlyList<ProcessLiveEntry> TopLiveIo,
    IReadOnlyList<ProcessLiveEntry> TopCumulativeWrite,
    SearchIndexerSummary SearchIndexer,
    FileMetric NvidiaNvlog,
    IReadOnlyList<EventLogFileSummary> EventLogs,
    IReadOnlyList<AnomalyItem> Anomalies);

public sealed record ProcessGroupSummary(string Name, int Count, double SumWorkingSetMb, double SumPrivateMemoryMb, int SumHandles, int SumThreads);

public sealed record ProcsReport(
    DateTimeOffset CapturedAtLocal,
    int ProcessCount,
    IReadOnlyList<ProcessGroupSummary> TopGroupsByMemory,
    IReadOnlyList<ProcessLiveEntry> SingleCoreSpinners,
    IReadOnlyList<ProcessLiveEntry> HighHandlesOrThreads,
    IReadOnlyList<ProcessLiveEntry> PrivateMemoryOutliers,
    IReadOnlyList<ProcessLiveEntry> OrphanedInteresting);

public sealed record DriverStatus(string Name, string DisplayName, string State, string StartMode, string Path);

public sealed record HardwareReport(
    DateTimeOffset CapturedAtLocal,
    CpuSummary Cpu,
    string ActivePowerScheme,
    GpuSummary? Gpu,
    IReadOnlyList<DriverStatus> MonitoringDrivers,
    IReadOnlyList<ProcessLiveEntry> MonitoringProcesses,
    IReadOnlyList<AnomalyItem> Anomalies);

public sealed record StartupEntry(string Source, string Name, string Command, string State);

public sealed record StartupReport(
    DateTimeOffset CapturedAtLocal,
    IReadOnlyList<StartupEntry> RegistryRun,
    IReadOnlyList<StartupEntry> StartupFolders,
    IReadOnlyList<StartupEntry> ScheduledTasks,
    IReadOnlyList<DriverStatus> AutoMonitoringDrivers);

public sealed record CountBucket(string Key, int Count);

public sealed record EventLogChannelDetail(
    EventLogFileSummary File,
    int SampledEvents,
    int WindowMinutes,
    IReadOnlyList<CountBucket> TopEventIds,
    IReadOnlyList<CountBucket> TopImages,
    string? Error);

public sealed record EventLogReport(
    DateTimeOffset CapturedAtLocal,
    IReadOnlyList<EventLogChannelDetail> Channels);

public sealed record SnapshotDiffReport(
    DateTimeOffset Before,
    DateTimeOffset After,
    double CpuTimeDeltaPct,
    double CpuUtilDeltaPct,
    double RamUsedDeltaGb,
    int ProcessCountDelta,
    IReadOnlyList<string> VolumeFreeDeltas,
    IReadOnlyList<string> ResolvedAnomalies,
    IReadOnlyList<string> NewAnomalies);

public sealed record DirectorySizeEntry(string Name, string FullPath, double SizeGb);

public sealed record SpaceReport(
    DateTimeOffset CapturedAtLocal,
    string RootPath,
    int TopCount,
    IReadOnlyList<DirectorySizeEntry> Directories,
    IReadOnlyList<FileMetric> LargeRootFiles);

public sealed record DiskHealthEntry(
    int Number,
    string FriendlyName,
    string BusType,
    string MediaType,
    double SizeGb,
    double UnallocatedGb,
    string HealthStatus,
    int? WearPct,
    int? TempC,
    long? ReadErrorsUncorrected,
    long? WriteErrorsUncorrected,
    int? PowerOnHours);

public sealed record VssShadowStorageEntry(string Volume, string Used, string Allocated, string Maximum);

public sealed record StorageReport(
    DateTimeOffset CapturedAtLocal,
    IReadOnlyList<DiskHealthEntry> Disks,
    IReadOnlyList<VssShadowStorageEntry> ShadowStorage,
    IReadOnlyList<AnomalyItem> Anomalies);

public sealed record ErrorEventGroup(
    string Provider,
    string EventId,
    int Count,
    int CriticalCount,
    string? SampleDetail,
    DateTimeOffset? LatestUtc);

public sealed record ErrorChannelSummary(
    string LogName,
    int Days,
    int SampledEvents,
    IReadOnlyList<ErrorEventGroup> TopGroups,
    string? Error);

public sealed record ErrorsReport(
    DateTimeOffset CapturedAtLocal,
    int Days,
    IReadOnlyList<ErrorChannelSummary> Channels);

public sealed record ServiceAuditEntry(
    string Name,
    string DisplayName,
    bool IsDriver,
    string State,
    string StartMode,
    string RawPath,
    string NormalizedPath,
    bool PathExists);

public sealed record DuplicateServiceBinary(string NormalizedPath, IReadOnlyList<string> ServiceNames);

public sealed record AuditPolicyStatus(int? ProcessCreationIncludeCmdLine, int? SceNoApplyLegacyAuditPolicy);

public sealed record ServicesReport(
    DateTimeOffset CapturedAtLocal,
    IReadOnlyList<ServiceAuditEntry> KeyServices,
    AuditPolicyStatus AuditPolicy,
    IReadOnlyList<ServiceAuditEntry> BrokenAutoPaths,
    IReadOnlyList<DuplicateServiceBinary> DuplicateAutoBinaries,
    IReadOnlyList<AnomalyItem> Anomalies);
