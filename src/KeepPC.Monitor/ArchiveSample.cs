using System.Text.Json.Serialization;
using KeepPC.Core;

namespace KeepPC.Monitor;

public sealed record ArchiveSample(Guid SessionId, long Sequence, DateTimeOffset CapturedAtUtc,
    TimeSpan Elapsed, TimeSpan? SessionElapsed, double? CounterSeconds, CpuSummary Cpu,
    MemorySummary Memory, IReadOnlyList<PhysicalDiskSummary> PhysicalDisks, DeviceActivity Devices, int ProcessCount)
{
    public string Key => new SampleId(SessionId, Sequence).ToString();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ProcessLiveEntry[] Processes { get; internal set; } = [];

    internal static ArchiveSample From(Guid session, ArchiveEntry entry)
    {
        var p = entry.Point;
        var devices = p.Devices;
        if (devices.Network.Any(n => n.LocalAddress != null))
            devices = devices with { Network = devices.Network.Select(n => n with { LocalAddress = null }).ToArray() };
        return new(session, p.Sequence, p.CapturedAtUtc, p.Elapsed, p.SessionElapsed, entry.CounterSeconds,
            p.Cpu, p.Memory, p.PhysicalDisks, devices, p.ProcessCount);
    }

    public double? DiskMbPerSec => PhysicalDisks.Count > 0 && PhysicalDisks.All(d => d.ReadMbPerSec.HasValue && d.WriteMbPerSec.HasValue)
        ? PhysicalDisks.Sum(d => d.ReadMbPerSec!.Value + d.WriteMbPerSec!.Value) : null;
    public double? GpuPct => Devices.Graphics.Where(g => g.Hardware != false).Max(g => g.BusyPct);
}

public sealed record ArchiveMinute(DateOnly Day, Guid SessionId, long FirstSequence, int Count,
    DateTimeOffset FirstUtc, DateTimeOffset LastUtc, double? CpuPeak, double? MemoryPeakGb, double? DiskPeakMbPerSec,
    double? NetworkPeakBitsPerSec, double? GpuPeak)
{
    public string FirstKey => new SampleId(SessionId, FirstSequence).ToString();
    public string LastKey => new SampleId(SessionId, FirstSequence + Count - 1).ToString();
    internal long Offset { get; init; }
    internal int Length { get; init; }
    internal byte[] Digest { get; init; } = [];
}

[JsonSourceGenerationOptions(RespectRequiredConstructorParameters = true, Converters = [typeof(FiniteMeasurementConverter)])]
[JsonSerializable(typeof(ArchiveSample[]))]
[JsonSerializable(typeof(ArchiveMinute[]))]
internal sealed partial class ArchiveJsonContext : JsonSerializerContext;
