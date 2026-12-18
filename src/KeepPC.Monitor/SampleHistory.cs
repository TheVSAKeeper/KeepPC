using KeepPC.Core;

namespace KeepPC.Monitor;

public sealed record HistoryPoint(long Sequence, DateTimeOffset CapturedAtUtc, TimeSpan Elapsed,
    CpuSummary Cpu, MemorySummary Memory, IReadOnlyList<PhysicalDiskSummary> PhysicalDisks,
    int ProcessCount, IReadOnlyList<ProcessLiveEntry> TopCpu, IReadOnlyList<ProcessLiveEntry> TopIo,
    IReadOnlyList<ProcessLiveEntry> TopMemory, IReadOnlyList<AnomalyItem> Anomalies)
{
    public IReadOnlyList<ProcessLiveEntry> TopDisk { get; init; } = [];
    public IReadOnlyList<ProcessLiveEntry> TopNetwork { get; init; } = [];
    public IReadOnlyDictionary<string, ProcessLiveEntry[]> TopGraphics { get; init; } = new Dictionary<string, ProcessLiveEntry[]>();
    public DeviceActivity Devices { get; init; } = new([], []);
    public IReadOnlyList<string> PeakMetrics { get; init; } = [];
}

public sealed record HistoryReport(int Version, Guid SessionId, long LastSequence,
    TimeSpan Period, TimeSpan Retention, DateTimeOffset? OldestAvailableUtc,
    DateTimeOffset? LatestAvailableUtc, IReadOnlyList<HistoryPoint> Samples)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ProcessLiveEntry>? LatestProcesses { get; init; }
}

internal sealed class SampleHistory(TimeSpan period, TimeSpan retention, TimeProvider clock)
{
    private readonly record struct Entry(long Sequence, long Timestamp, LiveSample Sample);

    private readonly Queue<Entry> _samples = new();
    private readonly Lock _gate = new();
    private readonly Guid _session = Guid.NewGuid();
    private long _sequence;

    public void Append(LiveSample sample)
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            _samples.Enqueue(new Entry(++_sequence, now, sample));
        }
    }

    private void Trim(long now)
    {
        while (_samples.TryPeek(out var oldest) && clock.GetElapsedTime(oldest.Timestamp, now) >= retention)
        {
            _samples.Dequeue();
        }
    }

    public HistoryReport Read(HistoryQuery query, bool latestOnly = false)
    {
        query.Validate();
        Entry[] selected;
        long last;
        DateTimeOffset? oldest;
        DateTimeOffset? latest;
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            last = _sequence;
            oldest = _samples.Count == 0 ? null : _samples.Peek().Sample.CapturedAtUtc;
            latest = _samples.Count == 0 ? null : _samples.Last().Sample.CapturedAtUtc;
            selected = latestOnly ? _samples.TakeLast(1).ToArray() : _samples.Where(item => query.Seconds == 0 ||
                clock.GetElapsedTime(item.Timestamp, now).TotalSeconds < query.Seconds).ToArray();
        }

        // Sorting and diagnosis never hold up the sampler.
        var points = selected.Select(entry =>
        {
            var sample = entry.Sample;
            var processes = sample.Processes.Where(p => query.Pid == 0 || p.Pid == query.Pid).ToArray();
            return new HistoryPoint(entry.Sequence, sample.CapturedAtUtc, sample.Elapsed, sample.Cpu,
                sample.Memory, sample.PhysicalDisks, sample.Processes.Count,
                processes.Where(p => p.HasCpuRate == true).OrderByDescending(p => p.CpuPct).Take(query.Top).ToArray(),
                processes.Where(p => p.HasReadRate == true && p.HasWriteRate == true)
                    .OrderByDescending(p => p.ReadKbPerSec + p.WriteKbPerSec).Take(query.Top).ToArray(),
                processes.OrderByDescending(p => p.PrivateMemoryMb).Take(query.Top).ToArray(),
                Diagnostics.EvaluateSnapshotAnomalies(sample.Cpu, sample.Memory, [], sample.PhysicalDisks, processes))
            {
                Devices = sample.Devices,
                TopDisk = processes.Where(p => p.DiskBytesPerSec.HasValue).OrderByDescending(p => p.DiskBytesPerSec).Take(query.Top).ToArray(),
                TopNetwork = processes.Where(p => p.NetworkBitsPerSec.HasValue).OrderByDescending(p => p.NetworkBitsPerSec).Take(query.Top).ToArray(),
                TopGraphics = sample.Devices.Graphics.Where(g => g.Hardware != false).ToDictionary(g => g.Id,
                    g => processes.Where(p => p.Gpu?.Adapters.ContainsKey(g.Id) == true)
                        .OrderByDescending(p => p.Gpu!.Adapters[g.Id]).Take(query.Top).ToArray())
            };
        }).ToArray();
        return new HistoryReport(1, _session, last, period, retention, oldest, latest, points)
        { LatestProcesses = latestOnly && selected.Length != 0 && query.Pid == 0 ? selected[^1].Sample.Processes : null };
    }
}

public readonly record struct HistoryQuery(int Seconds, int Top, int Pid)
{
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Top);
        ArgumentOutOfRangeException.ThrowIfNegative(Pid);
    }
}
