using KeepPC.Core;

namespace KeepPC.Monitor;

public sealed record HistoryPoint(long Sequence, DateTimeOffset CapturedAtUtc, TimeSpan Elapsed,
    CpuSummary Cpu, MemorySummary Memory, IReadOnlyList<PhysicalDiskSummary> PhysicalDisks,
    int ProcessCount, IReadOnlyList<ProcessLiveEntry> TopCpu, IReadOnlyList<ProcessLiveEntry> TopIo,
    IReadOnlyList<ProcessLiveEntry> TopMemory, IReadOnlyList<AnomalyItem> Anomalies)
{
    public TimeSpan? SessionElapsed { get; init; }
    public Guid? SourceSessionId { get; init; }
    public bool StartsCollectorRun { get; init; }
    public bool IsRestored { get; init; }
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
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<int, ProcessActivity>? WindowActivity { get; init; }
    public bool SupportsWindowQuery { get; init; }
    public long? OldestAvailableSequence { get; init; }

    public bool Contains(HistoryPoint point) => OldestAvailableSequence is long first
        ? point.Sequence >= first && point.Sequence <= LastSequence
        : OldestAvailableUtc <= point.CapturedAtUtc;

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ProcessLiveEntry>? LatestProcesses { get; init; }
}

internal sealed class SampleHistory(TimeSpan period, TimeSpan retention, TimeProvider clock)
{
    private readonly record struct Entry(long Sequence, long Timestamp, LiveSample? Sample, HistoryPoint? Saved);

    private readonly Queue<Entry> _samples = new();
    private readonly Lock _gate = new();
    private readonly Guid _session = Guid.NewGuid();
    private long _start = clock.GetTimestamp();
    private long _sequence;
    private bool _startsRun = true;
    private long _firstLiveSequence;
    private IReadOnlyDictionary<int, ProcessActivity>? _activity;

    public void Append(LiveSample sample)
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            _activity = sample.Activity;
            _samples.Enqueue(new Entry(++_sequence, now, sample with { Activity = null }, null));
            if (_startsRun)
            {
                _firstLiveSequence = _sequence;
                _startsRun = false;
            }
        }
    }

    internal HistoryCheckpoint Capture(string owner, Guid boot)
    {
        lock (_gate)
        {
            long now = clock.GetTimestamp();
            Trim(now);
            return new(HistoryCheckpoint.Format, owner, boot, clock.TimestampFrequency, _start, now, _sequence,
                _samples.Select(Archive).ToArray());
        }
    }

    private CheckpointSample Archive(Entry entry)
    {
        if (entry.Saved is { } saved)
            return CheckpointSample.From(entry.Timestamp, saved.Sequence, saved.SourceSessionId!.Value,
                saved.StartsCollectorRun, saved.CapturedAtUtc, saved.Elapsed, saved.Cpu, saved.Memory,
                saved.PhysicalDisks, saved.ProcessCount, saved.Devices);

        var sample = entry.Sample!;
        return CheckpointSample.From(entry.Timestamp, entry.Sequence, _session, entry.Sequence == _firstLiveSequence,
            sample.CapturedAtUtc, sample.Elapsed, sample.Cpu, sample.Memory, sample.PhysicalDisks,
            sample.Processes.Count, sample.Devices);
    }

    internal void ValidateCheckpoint(HistoryCheckpoint checkpoint, string owner, Guid boot) =>
        checkpoint.Validate(owner, boot, clock, clock.GetTimestamp());

    internal void Restore(HistoryCheckpoint checkpoint)
    {
        lock (_gate)
        {
            if (_sequence != 0) throw new InvalidOperationException("Сбор истории уже начат.");
            _start = checkpoint.StartTimestamp;
            _sequence = checkpoint.LastSequence;
            long now = clock.GetTimestamp();
            foreach (var item in checkpoint.Samples)
            {
                if (clock.GetElapsedTime(item.Timestamp, now) < retention)
                    _samples.Enqueue(new Entry(item.Sequence, item.Timestamp, null,
                        item.ToPoint(clock.GetElapsedTime(_start, item.Timestamp))));
            }
        }
    }

    private void Trim(long now)
    {
        while (_samples.TryPeek(out var oldest) && clock.GetElapsedTime(oldest.Timestamp, now) >= retention)
        {
            _samples.Dequeue();
        }
    }

    public HistoryReport Read(HistoryQuery query, bool latestOnly = false, bool fullLatestMemory = false)
    {
        query.Validate();
        Entry[] selected;
        IReadOnlyDictionary<int, ProcessActivity>? activity;
        long first, last;
        DateTimeOffset? oldest;
        DateTimeOffset? latest;
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            last = _sequence;
            activity = (latestOnly || fullLatestMemory) && query.Pid == 0 ? _activity : null;
            first = _samples.Count == 0 ? last + 1 : _samples.Peek().Sequence;
            oldest = _samples.Count == 0 ? null : CapturedAt(_samples.Peek());
            latest = _samples.Count == 0 ? null : CapturedAt(_samples.Last());
            selected = latestOnly ? _samples.TakeLast(1).ToArray() : _samples.Where(item => query.Seconds == 0 ||
                clock.GetElapsedTime(item.Timestamp, now).TotalSeconds < query.Seconds).ToArray();
        }

        // Sorting and diagnosis never hold up the sampler.
        var points = selected.Select(entry =>
        {
            if (entry.Saved is { } saved) return saved;
            var sample = entry.Sample!;
            var processes = sample.Processes.Where(p => query.Pid == 0 || p.Pid == query.Pid).ToArray();
            return new HistoryPoint(entry.Sequence, sample.CapturedAtUtc, sample.Elapsed, sample.Cpu,
                sample.Memory, sample.PhysicalDisks, sample.Processes.Count,
                processes.Where(p => p.CpuRate.HasValue).OrderByDescending(p => p.CpuPct).Take(query.Top).ToArray(),
                processes.Where(p => p.IoRate.HasValue)
                    .OrderByDescending(p => p.IoRate).Take(query.Top).ToArray(),
                processes.OrderByDescending(p => p.PrivateMemoryMb)
                    .Take(fullLatestMemory && entry.Sequence == last ? processes.Length : query.Top).ToArray(),
                Diagnostics.EvaluateSnapshotAnomalies(sample.Cpu, sample.Memory, [], sample.PhysicalDisks, processes))
            {
                SessionElapsed = clock.GetElapsedTime(_start, entry.Timestamp),
                SourceSessionId = _session,
                StartsCollectorRun = entry.Sequence == _firstLiveSequence,
                Devices = sample.Devices,
                TopDisk = processes.Where(p => p.DiskBytesPerSec.HasValue).OrderByDescending(p => p.DiskBytesPerSec).Take(query.Top).ToArray(),
                TopNetwork = processes.Where(p => p.NetworkBitsPerSec.HasValue).OrderByDescending(p => p.NetworkBitsPerSec).Take(query.Top).ToArray(),
                TopGraphics = sample.Devices.Graphics.Where(g => g.Hardware != false).ToDictionary(g => g.Id,
                    g => processes.Where(p => p.Gpu?.Adapters.ContainsKey(g.Id) == true)
                        .OrderByDescending(p => p.Gpu!.Adapters[g.Id]).Take(query.Top).ToArray())
            };
        }).ToArray();
        return new HistoryReport(1, _session, last, period, retention, oldest, latest, points)
        {
            WindowActivity = selected.Length > 0 ? activity : null,
            SupportsWindowQuery = true,
            OldestAvailableSequence = first,
            LatestProcesses = latestOnly && selected.Length != 0 && query.Pid == 0 ? selected[^1].Sample?.Processes : null
        };
    }

    private static DateTimeOffset CapturedAt(Entry entry) => entry.Sample?.CapturedAtUtc ?? entry.Saved!.CapturedAtUtc;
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
