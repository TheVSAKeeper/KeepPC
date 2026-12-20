using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

// Owned by one window. The worker receives only new host processes and returns
// short captions. All dictionary changes run on the window's dispatcher.
internal sealed class LaunchLabels(Func<ProcessLiveEntry, string?>? inspect = null)
{
    private sealed class Slot
    {
        internal long LastSequence;
        internal long LastTimestamp;
        internal string? Label;
    }

    private readonly Dictionary<ProcessInstance, Slot> _labels = [];
    private readonly Func<ProcessLiveEntry, string?> _inspect = inspect ?? ProcessDetails.Purpose;
    private Guid _session;
    private int _generation;
    internal bool Enabled { get; private set; }

    internal void Enable(bool value)
    {
        if (Enabled == value) return;
        Enabled = value;
        Reset(Guid.Empty);
    }

    private void Reset(Guid session)
    {
        Interlocked.Increment(ref _generation);
        _session = session;
        _labels.Clear();
    }

    internal string? For(Guid session, ProcessStatistic row) =>
        row.Pid is int pid && row.StartedAtUtc is { } time && session == _session
            ? _labels.GetValueOrDefault(new(pid, time.UtcTicks))?.Label : null;

    internal string? For(ProcessLiveEntry row, Guid? session = null) =>
        Enabled && (!session.HasValue || session == _session) && ProcessInstance.From(row) is { } key
            ? _labels.GetValueOrDefault(key)?.Label : null;

    internal async Task<bool> ObserveAsync(HistoryReport report)
    {
        if (!Enabled) return false;
        bool changed = false;
        if (_session != report.SessionId)
        {
            changed = _labels.Count > 0;
            Reset(report.SessionId);
        }

        long now = TimeProvider.System.GetTimestamp();
        if (!report.WholeSession)
        {
            foreach (var (key, slot) in _labels)
            {
                bool gone = report.OldestAvailableSequence is long first ? slot.LastSequence < first :
                    TimeProvider.System.GetElapsedTime(slot.LastTimestamp, now) >= report.Retention;
                if (!gone) continue;
                _labels.Remove(key);
                changed |= slot.Label != null;
            }
        }

        if (report.LatestProcesses == null || report.Samples.Count == 0) return changed;
        List<(ProcessInstance Key, ProcessLiveEntry Entry)>? pending = null;
        foreach (var row in report.LatestProcesses)
        {
            if (!LaunchPurpose.Supports(row.Name) || ProcessInstance.From(row) is not { } key) continue;
            if (!_labels.TryGetValue(key, out var slot))
            {
                _labels[key] = slot = new();
                (pending ??= []).Add((key, row));
            }
            slot.LastSequence = report.Samples[^1].Sequence;
            slot.LastTimestamp = now;
        }
        if (pending == null) return changed;
        int generation = Volatile.Read(ref _generation);
        var results = await Task.Run(() =>
        {
            var labels = new List<(ProcessInstance Key, string Label)>();
            foreach (var (key, entry) in pending)
            {
                if (Volatile.Read(ref _generation) != generation) break;
                if (_inspect(entry) is { } label) labels.Add((key, label));
            }
            return labels;
        });
        if (generation != Volatile.Read(ref _generation)) return false;
        foreach (var (key, label) in results)
        {
            if (!_labels.TryGetValue(key, out var slot)) continue;
            slot.Label = label;
            changed = true;
        }
        return changed;
    }
}
