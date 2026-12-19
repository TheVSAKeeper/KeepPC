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
    public IReadOnlyList<NetworkProcess> NetworkProcesses { get; init; } = [];
    public IReadOnlyDictionary<string, ProcessLiveEntry[]> TopGraphics { get; init; } = new Dictionary<string, ProcessLiveEntry[]>();
    public DeviceActivity Devices { get; init; } = new([], []);
    public IReadOnlyList<string> PeakMetrics { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public string? NetworkNotice => IsRestored ? "После обновления сохранены только общие показатели." :
        Devices.Traffic != null ? Devices.Traffic.Limitation :
        TopNetwork.Count > 0 ? "Доступен только рейтинг сети без разбивки по направлениям. Обновите и перезапустите сборщик KeepPC." :
        "Для подробного учёта сети обновите и перезапустите сборщик KeepPC.";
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
    private readonly record struct Entry(long Timestamp, HistoryPoint Point, StoredProcess[]? Processes);

    private readonly ProcessHistory _processes = new();
    private IReadOnlyList<ProcessLiveEntry>? _latestProcesses;

    private readonly Queue<Entry> _samples = new();
    private readonly Lock _gate = new();
    private readonly Guid _session = Guid.NewGuid();
    private long _start = clock.GetTimestamp();
    private long _sequence;
    private bool _startsRun = true;
    private IReadOnlyDictionary<int, ProcessActivity>? _activity;

    public void Append(LiveSample sample)
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            var rows = _processes.Pack(sample.Processes);
            var point = new HistoryPoint(++_sequence, sample.CapturedAtUtc, sample.Elapsed, sample.Cpu, sample.Memory,
                sample.PhysicalDisks, rows.Length, [], [], [], [])
            {
                SessionElapsed = clock.GetElapsedTime(_start, now),
                SourceSessionId = _session,
                StartsCollectorRun = _startsRun,
                Devices = sample.Devices
            };
            _samples.Enqueue(new(now, point, rows));
            _startsRun = false;
            _activity = sample.Activity;
            _latestProcesses = sample.Processes;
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

    private static CheckpointSample Archive(Entry entry)
    {
        var point = entry.Point;
        return CheckpointSample.From(entry.Timestamp, point.Sequence, point.SourceSessionId!.Value,
            point.StartsCollectorRun, point.CapturedAtUtc, point.Elapsed, point.Cpu, point.Memory,
            point.PhysicalDisks, point.ProcessCount, point.Devices);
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
                    _samples.Enqueue(new Entry(item.Timestamp, item.ToPoint(clock.GetElapsedTime(_start, item.Timestamp)), null));
            }
        }
    }

    private void Trim(long now)
    {
        while (_samples.TryPeek(out var oldest) && clock.GetElapsedTime(oldest.Timestamp, now) >= retention)
        {
            _samples.Dequeue();
        }
        if (_samples.Count == 0 && _latestProcesses != null)
        {
            _latestProcesses = null;
            _activity = null;
            _processes.Clear();
        }
    }

    public HistoryReport Read(HistoryQuery query, bool latestOnly = false, bool fullLatestMemory = false)
    {
        query.Validate();
        Entry[] selected;
        IReadOnlyList<ProcessLiveEntry>? live;
        IReadOnlyDictionary<int, ProcessActivity>? activity;
        long first, last;
        DateTimeOffset? oldest;
        DateTimeOffset? latest;
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            last = _sequence;
            live = _latestProcesses;
            activity = (latestOnly || fullLatestMemory) && query.Pid == 0 ? _activity : null;
            first = _samples.Count == 0 ? last + 1 : _samples.Peek().Point.Sequence;
            oldest = _samples.Count == 0 ? null : _samples.Peek().Point.CapturedAtUtc;
            latest = _samples.Count == 0 ? null : _samples.Last().Point.CapturedAtUtc;
            selected = latestOnly ? _samples.TakeLast(1).ToArray() : _samples.Where(item => query.Seconds == 0 ||
                clock.GetElapsedTime(item.Timestamp, now).TotalSeconds < query.Seconds).ToArray();
        }

        // Sorting and diagnosis never hold up the sampler.
        var rankings = new ProcessRankings(query);
        var points = selected.Select(entry => entry.Processes == null ? entry.Point :
            rankings.Read(entry.Point, entry.Processes,
                entry.Point.Sequence == last ? live : null, fullLatestMemory)).ToArray();
        return new HistoryReport(1, _session, last, period, retention, oldest, latest, points)
        {
            WindowActivity = selected.Length > 0 ? activity : null,
            SupportsWindowQuery = true,
            OldestAvailableSequence = first,
            LatestProcesses = latestOnly && selected.Length != 0 && query.Pid == 0 ? live : null
        };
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
