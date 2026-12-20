using KeepPC.Core;

namespace KeepPC.Monitor;

internal sealed class ProcessStatistics(ProcessQuery query, ProcessIdentity? selected)
{
    // A row without a creation time is only attributable within its original sample.
    private readonly Dictionary<(int Pid, long Start), Counter> _runs = [];
    private readonly Dictionary<string, Counter> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Counter> _counters = [];
    private readonly List<Counter> _touched = [];
    private readonly List<ProcessLiveEntry> _snapshot = [];

    public ProcessMoment Add(HistoryPoint point, ProcessBatch? batch, double? counterSeconds)
    {
        double seconds = query.Metric is ProcessMetric.Cpu or ProcessMetric.Read or ProcessMetric.Write
            ? counterSeconds ?? point.Elapsed.TotalSeconds : point.Elapsed.TotalSeconds;
        double? series = null;
        if (batch != null)
        {
            for (int i = 0; i < batch.Count; i++)
            {
                var row = batch[i];
                if (query.Pid != 0 && query.Pid != row.Pid) continue;
                if (selected != null && !Matches(row, point.Sequence)) continue;
                if (query.Snapshot) _snapshot.Add(row.Restore());

                var counter = CounterFor(row, point.Sequence);
                if (counter.Begin(row.Identity, point.Sequence, batch, query.ByName)) _touched.Add(counter);
                counter.Include(Read(row), query.Metric);
            }
            foreach (var counter in _touched)
            {
                counter.Record(point, seconds, query.Metric);
                if (selected != null) series = counter.Value;
            }
            _touched.Clear();
        }
        return new(point.Sequence, point.CapturedAtUtc, point.Elapsed, point.SessionElapsed, batch != null, series);
    }

    private bool Matches(StoredProcess row, long sequence) => query.ByName
        ? string.Equals(row.Name, selected!.Name, StringComparison.OrdinalIgnoreCase)
        : row.Pid == selected!.Pid && (selected.StartedAtUtc is { } start
            ? row.StartedAtUtc == start : sequence == query.Series!.Value.Sequence);

    private Counter CounterFor(StoredProcess row, long sequence)
    {
        Counter? counter;
        if (query.ByName)
        {
            if (_names.TryGetValue(row.Name, out counter)) return counter;
            _names.Add(row.Name, counter = new(row.Identity, sequence));
        }
        else
        {
            var key = (row.Pid, row.StartedAtUtc?.UtcTicks ?? -sequence);
            if (_runs.TryGetValue(key, out counter)) return counter;
            _runs.Add(key, counter = new(row.Identity, sequence));
        }
        _counters.Add(counter);
        return counter;
    }

    private double? Read(StoredProcess row) => query.Metric switch
    {
        ProcessMetric.Cpu => row.CpuRate,
        ProcessMetric.WorkingSet => row.WorkingSetMb,
        ProcessMetric.Private => row.PrivateMemoryMb,
        ProcessMetric.Gpu => row.Measurements.GpuBusy,
        ProcessMetric.Disk => row.Disk,
        ProcessMetric.Network => row.Network,
        ProcessMetric.Receive => row.Traffic?.ReceiveBitsPerSec,
        ProcessMetric.Send => row.Traffic?.SendBitsPerSec,
        ProcessMetric.Read => row.Measurements.ReadRate,
        ProcessMetric.Write => row.WriteRate,
        ProcessMetric.Threads => row.Threads,
        ProcessMetric.Handles => row.Measurements.Handles,
        _ => throw new ArgumentOutOfRangeException(nameof(query))
    };

    internal ProcessReport Finish(Guid session, ProcessMoment[] samples, MemorySummary? memory)
    {
        double? limit = query.Metric switch
        {
            ProcessMetric.Cpu or ProcessMetric.Gpu => 100,
            ProcessMetric.WorkingSet => memory?.TotalGb * 1024,
            ProcessMetric.Private => memory?.CommitTotalGb * 1024,
            _ => null
        };
        return new(session, query.Metric, query.ByName, limit > 0 ? limit : null, samples,
            _counters.Select(c => c.Summary(query.ByName)).ToArray())
        {
            Snapshot = query.Snapshot ? _snapshot.ToArray() : null
        };
    }

    private sealed class Counter(ProcessIdentity first, long firstSequence)
    {
        private ProcessIdentity? _parent;
        private int _observed, _measured;
        private double _weighted, _duration;
        private double? _peak, _total;
        private ProcessAnchor _last;
        private DateTimeOffset? _peakAt;
        private long? _peakSequence;

        public double? Value { get; private set; }

        internal bool Begin(ProcessIdentity identity, long sequence, ProcessBatch batch, bool grouped)
        {
            if (_last.Sequence == sequence) return false;
            _last = new(identity.Pid, sequence);
            if (!grouped && _parent == null && identity is { ParentAlive: true, ParentPid: > 0, StartedAtUtc: { } child }
                && identity.ParentPid != identity.Pid && batch.ForPid(identity.ParentPid) is { Count: 1 } match
                && match[0].Identity is { StartedAtUtc: { } created } parent && created <= child
                && parent.Name == identity.ParentName)
                _parent = parent;
            _observed++;
            Value = 0;
            return true;
        }

        // Sum concurrent readings before computing peaks. Busy percentages refer to different
        // GPU engines, so only the busiest observed engine has a defined group percentage.
        internal void Include(double? reading, ProcessMetric metric)
        {
            Value = reading is { } value && double.IsFinite(value) && Value is { } previous
                ? metric == ProcessMetric.Gpu ? Math.Max(previous, value) : previous + value
                : null;
        }

        internal void Record(HistoryPoint point, double seconds, ProcessMetric metric)
        {
            if (Value is not double value || seconds <= 0 || !double.IsFinite(seconds))
            {
                Value = null;
                return;
            }
            _measured++;
            _duration += seconds;
            _weighted += value * seconds;
            if (!_peak.HasValue || value > _peak)
            {
                _peak = value;
                _peakAt = point.CapturedAtUtc;
                _peakSequence = point.Sequence;
            }
            double? multiplier = metric switch
            {
                ProcessMetric.Cpu when point.Cpu.LogicalProcessors > 0 => point.Cpu.LogicalProcessors / 100d,
                ProcessMetric.Disk => 1,
                ProcessMetric.Read or ProcessMetric.Write => 1024,
                ProcessMetric.Network or ProcessMetric.Receive or ProcessMetric.Send => 1d / 8,
                _ => null
            };
            if (multiplier.HasValue) _total = _total.GetValueOrDefault() + value * seconds * multiplier;
        }

        internal ProcessStatistic Summary(bool group) => new(first.Name, group ? null : first.Pid,
            group ? null : first.StartedAtUtc, group ? null : first.ParentPid, _parent?.Name,
            firstSequence, _last.Sequence, _observed, _measured, _duration > 0 ? _weighted / _duration : null,
            _peak, _peakSequence, _peakAt, _total, _last)
        { ParentStartedAtUtc = _parent?.StartedAtUtc };
    }
}
