using System.Collections.ObjectModel;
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
    public IReadOnlyDictionary<string, ProcessLiveEntry[]> TopGraphics { get; init; } = ReadOnlyDictionary<string, ProcessLiveEntry[]>.Empty;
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
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WholeSession => Retention == TimeSpan.Zero;

    public bool Contains(HistoryPoint point) => OldestAvailableSequence is long first
        ? point.Sequence >= first && point.Sequence <= LastSequence
        : OldestAvailableUtc <= point.CapturedAtUtc;

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ProcessLiveEntry>? LatestProcesses { get; init; }
}

internal sealed class SampleHistory(TimeSpan period, TimeSpan? retention, TimeProvider clock)
{
    private readonly record struct Entry(long Timestamp, HistoryPoint Point, ProcessBatch? Processes,
        double? ProcessCounterSeconds = null);

    private readonly ProcessHistory _processes = new();
    private IReadOnlyList<ProcessLiveEntry>? _latestProcesses;

    private readonly LinkedList<Entry> _samples = new();
    private readonly Lock _gate = new();
    private readonly Guid _session = Guid.NewGuid();
    private long _start = clock.GetTimestamp();
    private long _sequence;
    private bool _startsRun = true;
    private IReadOnlyDictionary<int, ProcessActivity>? _activity;

    internal TimeSpan? Retention => retention;
    internal Guid SessionId => _session;
    internal long LastSequence => _sequence;

    public ArchiveEntry Append(LiveSample sample)
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            var rows = _processes.Pack(sample.Processes);
            var point = new HistoryPoint(++_sequence, sample.CapturedAtUtc, sample.Elapsed, sample.Cpu, sample.Memory,
                sample.PhysicalDisks, rows.Count, [], [], [], [])
            {
                SessionElapsed = clock.GetElapsedTime(_start, now),
                SourceSessionId = _session,
                StartsCollectorRun = _startsRun,
                Devices = sample.Devices
            };
            _samples.AddLast(new Entry(now, point, rows, sample.ProcessCounterSeconds));
            _startsRun = false;
            _activity = sample.Activity;
            _latestProcesses = sample.Processes;
            return new(point, rows, sample.ProcessCounterSeconds);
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
                if (retention == null || clock.GetElapsedTime(item.Timestamp, now) < retention)
                    _samples.AddLast(new Entry(item.Timestamp, item.ToPoint(clock.GetElapsedTime(_start, item.Timestamp)), null));
            }
        }
    }

    private void Trim(long now)
    {
        if (retention is not { } window) return;
        while (_samples.First is { } oldest && clock.GetElapsedTime(oldest.Value.Timestamp, now) >= window)
        {
            _samples.RemoveFirst();
        }
        if (_samples.Count == 0 && _latestProcesses != null)
        {
            _latestProcesses = null;
            _activity = null;
            _processes.Clear();
        }
    }

    private Entry[] SelectEntries(long now, HistoryQuery query, bool latestOnly)
    {
        if (_samples.Last is not { } last) return [];
        int seconds = query.Seconds;
        if (query.Sample is { } sample)
        {
            for (var node = last; node != null && node.Value.Point.Sequence >= sample.Sequence; node = node.Previous)
            {
                if (seconds != 0 && clock.GetElapsedTime(node.Value.Timestamp, now).TotalSeconds >= seconds) break;
                if (sample.Matches(node.Value.Point, _session)) return [node.Value];
            }
            return [];
        }
        if (latestOnly) return [last.Value];
        if (seconds == 0) return _samples.ToArray();

        int count = 0;
        for (var node = last; node != null && clock.GetElapsedTime(node.Value.Timestamp, now).TotalSeconds < seconds; node = node.Previous)
            count++;
        if (count == 0) return [];
        var entries = new Entry[count];
        for (var node = last; count > 0; node = node.Previous!)
            entries[--count] = node.Value;
        return entries;
    }

    private readonly record struct Selection(Entry[] Entries, long First, long Last,
        DateTimeOffset? Oldest, DateTimeOffset? Latest, IReadOnlyList<ProcessLiveEntry>? Live,
        IReadOnlyDictionary<int, ProcessActivity>? Activity);

    private Selection Select(HistoryQuery query, bool latestOnly, bool fullLatestMemory)
    {
        query.Validate();
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            Trim(now);
            return new(SelectEntries(now, query, latestOnly), _samples.First?.Value.Point.Sequence ?? _sequence + 1,
                _sequence, _samples.First?.Value.Point.CapturedAtUtc, _samples.Last?.Value.Point.CapturedAtUtc,
                query.Pid == 0 ? _latestProcesses : null, (latestOnly || fullLatestMemory) && query.Pid == 0 ? _activity : null);
        }
    }

    public HistoryReport Read(HistoryQuery query, bool latestOnly = false, bool fullLatestMemory = false)
    {
        var selection = Select(query, latestOnly, fullLatestMemory);
        return Render(selection, new ProcessRankings(query), selection.Entries, latestOnly, fullLatestMemory);
    }

    internal ProcessReport? ReadProcesses(ProcessQuery query, CancellationToken token)
    {
        ProcessQuery.Validate(query);
        token.ThrowIfCancellationRequested();
        if (query.Window is { } window && window.SessionId != _session) return null;
        var source = new HistoryQuery(query.Seconds, 1, 0)
        {
            Sample = query.Snapshot ? new(_session, query.Window!.Value.First) : null
        };
        // Hold the collector lock only to pin immutable batches. No rankings or per-row
        // snapshots are materialized while scanning an interval.
        ReadOnlySpan<Entry> entries = Select(source, false, false).Entries;
        if (query.Window is { } range)
        {
            while (!entries.IsEmpty && entries[^1].Point.Sequence > range.Last) entries = entries[..^1];
            while (!entries.IsEmpty && entries[0].Point.Sequence < range.First) entries = entries[1..];
            if (entries.IsEmpty || entries[^1].Point.Sequence != range.Last) return null;
        }
        ProcessIdentity? selected = null;
        if (query.Series is { } anchor)
        {
            long index = anchor.Sequence - entries[0].Point.Sequence;
            if (index < 0 || index >= entries.Length || entries[(int)index].Point.Sequence != anchor.Sequence ||
                entries[(int)index].Processes?.ForPid(anchor.Pid) is not { Count: 1 } match) return null;
            selected = match[0].Identity;
        }
        var statistics = new ProcessStatistics(query, selected);
        var samples = new ProcessMoment[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            ref readonly var entry = ref entries[i];
            samples[i] = statistics.Add(entry.Point, entry.Processes, entry.ProcessCounterSeconds);
        }
        return statistics.Finish(_session, samples, entries.IsEmpty ? null : entries[^1].Point.Memory);
    }

    internal HistoryReport ReadPeaks(HistoryQuery query, CancellationToken token)
    {
        var selection = Select(query, latestOnly: false, fullLatestMemory: false);
        var peaks = new HistoryPeaks();
        for (int i = 0; i < selection.Entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            ref readonly var entry = ref selection.Entries[i];
            peaks.Add(i, entry.Point, entry.Processes, query.Pid);
        }
        var rankings = new ProcessRankings(query);
        var points = peaks.Select(i => ReadPoint(selection, rankings, selection.Entries[i], fullLatestMemory: false));
        return Report(selection, points, latestOnly: false);
    }

    internal IEnumerable<HistoryReport> ReadBatches(HistoryQuery query, CancellationToken token)
    {
        // Pin one window for the whole export. Later eviction must not move its boundaries.
        var selection = Select(query, latestOnly: false, fullLatestMemory: false);
        var rankings = new ProcessRankings(query);
        const int BatchSize = 16;
        int offset = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            int length = Math.Min(BatchSize, selection.Entries.Length - offset);
            yield return Render(selection, rankings, selection.Entries.AsSpan(offset, length), latestOnly: false, fullLatestMemory: false);
            offset += length;
        } while (offset < selection.Entries.Length);
    }

    private HistoryReport Render(in Selection selection, ProcessRankings rankings, ReadOnlySpan<Entry> entries,
        bool latestOnly, bool fullLatestMemory)
    {
        var points = new HistoryPoint[entries.Length];
        for (int i = 0; i < entries.Length; i++)
            points[i] = ReadPoint(selection, rankings, entries[i], fullLatestMemory);
        return Report(selection, points, latestOnly);
    }

    private static HistoryPoint ReadPoint(in Selection selection, ProcessRankings rankings, in Entry entry, bool fullLatestMemory) =>
        entry.Processes == null ? entry.Point : rankings.Read(entry.Point, entry.Processes,
            entry.Point.Sequence == selection.Last ? selection.Live : null, fullLatestMemory);

    private HistoryReport Report(in Selection selection, HistoryPoint[] points, bool latestOnly) =>
        new(1, _session, selection.Last, period, retention ?? TimeSpan.Zero, selection.Oldest, selection.Latest, points)
        {
            WindowActivity = points.Length > 0 ? selection.Activity : null,
            SupportsWindowQuery = true,
            OldestAvailableSequence = selection.First,
            LatestProcesses = latestOnly && points.Length != 0 ? selection.Live : null
        };
}

public readonly record struct HistoryQuery(int Seconds, int Top, int Pid)
{
    internal SampleId? Sample { get; init; }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Top);
        ArgumentOutOfRangeException.ThrowIfNegative(Pid);
    }
}
