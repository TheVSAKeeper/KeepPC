using System.Text.Json.Serialization;
using KeepPC.Cli.Models;
using KeepPC.Monitor;

namespace KeepPC.Cli.Formatting;

internal sealed record MonitorSummary(long Samples, TimeSpan Elapsed, TimeSpan CpuTime,
    double AverageCpuPct, double PrivateMemoryMb, double PeakWorkingSetMb);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(SnapshotReport))]
[JsonSerializable(typeof(DiskReport))]
[JsonSerializable(typeof(ProcsReport))]
[JsonSerializable(typeof(HardwareReport))]
[JsonSerializable(typeof(StartupReport))]
[JsonSerializable(typeof(EventLogReport))]
[JsonSerializable(typeof(SnapshotDiffReport))]
[JsonSerializable(typeof(SpaceReport))]
[JsonSerializable(typeof(StorageReport))]
[JsonSerializable(typeof(ErrorsReport))]
[JsonSerializable(typeof(ServicesReport))]
[JsonSerializable(typeof(MonitorSummary))]
[JsonSerializable(typeof(HistoryReport))]
[JsonSerializable(typeof(ArchiveMinute[]))]
[JsonSerializable(typeof(ArchiveSample[]))]
[JsonSerializable(typeof(ProcessReport))]
[JsonSerializable(typeof(UsageReport))]
[JsonSerializable(typeof(HistoryExport))]
[JsonSerializable(typeof(KeepPC.Windows.ProcessorMeasurement))]
[JsonSerializable(typeof(NetworkReport))]
[JsonSerializable(typeof(NetworkRuleResult))]
internal sealed partial class ReportJsonContext : JsonSerializerContext;
