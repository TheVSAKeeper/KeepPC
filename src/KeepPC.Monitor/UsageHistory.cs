using KeepPC.Core;
using KeepPC.Windows;

namespace KeepPC.Monitor;

internal sealed class UsageHistory(Guid session, int sessionId, TimeSpan period, TimeSpan? retention,
    Func<int, DateTimeOffset, string?> identify)
{
    private readonly record struct Instance(int Pid, DateTimeOffset Started, string Key, string Name);
    private readonly record struct Presence(Instance Run, long Since, bool Launch);
    private Dictionary<int, Instance> _previous = [], _current = [];
    private readonly Dictionary<string, Presence> _apps = [];
    private readonly Dictionary<string, LinkedList<UsageInterval>> _details = [];
    private readonly LinkedList<UsageInterval> _coverage = [];
    private FocusReading _last;
    private DateTimeOffset? _time;
    private long _sequence;
    private bool _interrupted;
    internal Dictionary<DateOnly, UsageDay> Days { get; } = [];
    internal HashSet<DateOnly> Dirty { get; } = [];

    internal void Clear()
    {
        Days.Clear();
        Dirty.Clear();
        _previous.Clear();
        _details.Clear();
        _coverage.Clear();
        _time = null;
        _interrupted = false;
    }

    private Instance Resolve(ProcessLiveEntry row, DateTimeOffset started)
    {
        string name = Path.GetFileName(row.Name);
        var key = identify(row.Pid, started);
        if (key == null)
        {
            key = "name-" + name.ToUpperInvariant();
            name += " · по имени";
        }
        else if (name.ToLowerInvariant() is "svchost" or "dllhost" or "rundll32" or "dotnet" or "java" or "javaw" or "applicationframehost")
            name += " · общий хост";
        return new(row.Pid, started, key, name);
    }

    internal void Append(IReadOnlyList<ProcessLiveEntry> processes, DateTimeOffset time, long sequence, FocusReading focus)
    {
        long elapsed = focus.Milliseconds - _last.Milliseconds;
        long awake = (focus.AwakeTicks - _last.AwakeTicks) / TimeSpan.TicksPerMillisecond;
        var start = _time ?? time;
        bool continuous = elapsed > 0 && elapsed <= period.TotalMilliseconds * 1.5 && awake > 0 &&
            Math.Abs(awake - elapsed) <= 32 && time > start && Math.Abs((time - start).TotalMilliseconds - elapsed) <= 32;
        _apps.Clear();
        _current.Clear();
        for (int i = 0; i < processes.Count; i++)
        {
            var row = processes[i];
            if (row.SessionId != sessionId || row.SessionId == 0 || row.Pid <= 4 || row.StartedAtUtc is not { } created) continue;
            bool same = _previous.TryGetValue(row.Pid, out var old) && old.Started == created;
            var run = same ? old : Resolve(row, created);
            _current[row.Pid] = run;
            bool launched = !same && created > start && created <= time;
            long since = same ? 0 : launched ? Math.Clamp((long)(created - start).TotalMilliseconds, 0, elapsed > 0 ? elapsed : 0) : long.MaxValue;
            if (!_apps.TryGetValue(run.Key, out var present) || since < present.Since ||
                since == present.Since && run.Started < present.Run.Started)
                _apps[run.Key] = new(run, since, launched);
        }

        _sequence = sequence;
        if (continuous)
        {
            Account(start, time, elapsed, focus);
            AppendSpan(_coverage, new(start, time, UsageState.Closed, 0, default, sequence));
        }
        else if (_time != null && time > start)
            AppendSpan(_coverage, new(start, time, UsageState.Gap, 0, default, sequence));
        _interrupted = !continuous && (_time != null || Days.Count != 0);
        if (time < start)
        {
            _coverage.Clear();
            _details.Clear();
        }
        if (retention.HasValue) Trim(time - retention.Value);
        (_previous, _current) = (_current, _previous);
        _last = focus;
        _time = time;
    }

    private string? Owner(int pid)
    {
        if (!_current.TryGetValue(pid, out var now) || !_previous.TryGetValue(pid, out var before) ||
            now.Started != before.Started) return null;
        return now.Key;
    }

    private void Account(DateTimeOffset start, DateTimeOffset time, long elapsed, FocusReading focus)
    {
        long last = _last.Milliseconds;
        int pid = _last.Pid;
        bool valid = true;
        foreach (var change in focus.Changes)
        {
            if (change.Milliseconds < last || change.Milliseconds > focus.Milliseconds) valid = false;
            last = change.Milliseconds;
            pid = change.Pid;
        }
        if (!valid || pid != focus.Pid)
        {
            Slice(start, time, elapsed, 0, elapsed, null);
            return;
        }

        long offset = 0;
        string? active = Owner(_last.Pid);
        foreach (var change in focus.Changes)
        {
            long end = change.Milliseconds - _last.Milliseconds;
            if (end > offset) Slice(start, time, elapsed, offset, end, active);
            offset = end;
            active = Owner(change.Pid);
        }
        if (offset < elapsed) Slice(start, time, elapsed, offset, elapsed, active);
    }

    private void Slice(DateTimeOffset start, DateTimeOffset time, long elapsed, long offset, long end, string? active, long origin = 0)
    {
        DateTimeOffset Stamp(long ms) => ms == elapsed ? time : start.AddTicks((long)((time - start).Ticks * (double)ms / elapsed));
        var from = Stamp(offset);
        var until = Stamp(end);
        var date = DateOnly.FromDateTime(from.LocalDateTime);
        if (date != DateOnly.FromDateTime(until.LocalDateTime))
        {
            var midnight = new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
            long split = (long)Math.Round((midnight - start).TotalMilliseconds * elapsed / (time - start).TotalMilliseconds);
            if (split > offset && split < end)
            {
                Accumulate(date, from, midnight, offset + origin, split + origin, active);
                Slice(midnight, time, elapsed - split, 0, end - split, active, split + origin);
                return;
            }
        }
        Accumulate(date, from, until, offset + origin, end + origin, active);
    }

    private void Accumulate(DateOnly date, DateTimeOffset from, DateTimeOffset until, long offset, long end, string? active)
    {
        if (!Days.TryGetValue(date, out var day)) Days[date] = day = new() { From = from };
        day.HasGaps |= _interrupted;
        Dirty.Add(date);
        if (day.From > from) day.From = from;
        if (day.Until < until) day.Until = until;
        day.Observed += end - offset;
        if (active != null) day.KnownFocus += end - offset;

        foreach (var (key, app) in _apps)
        {
            long since = Math.Max(offset, app.Since);
            if (since >= end) continue;
            var state = active == null ? UsageState.Unknown :
                active == key ? UsageState.Foreground : UsageState.Background;
            day.Add(key, app.Run.Name, end - since, state, app.Launch && since == app.Since ? 1 : 0);
            if (!_details.TryGetValue(key, out var spans)) _details.Add(key, spans = []);
            var observed = since == offset ? from : from.AddTicks((long)((until - from).Ticks * (double)(since - offset) / (end - offset)));
            AppendSpan(spans, new(observed, until, state, app.Run.Pid, app.Run.Started, _sequence));
        }
    }

    private static void AppendSpan(LinkedList<UsageInterval> spans, UsageInterval item)
    {
        if (spans.Last is { Value: var last } node && last.Until == item.From && last.State == item.State &&
            DateOnly.FromDateTime(last.From.LocalDateTime) == DateOnly.FromDateTime(item.From.LocalDateTime) &&
            last.Pid == item.Pid && last.Started == item.Started)
            node.Value = item with { From = last.From };
        else spans.AddLast(item);
    }

    private void Trim(DateTimeOffset cutoff)
    {
        static void Clip(LinkedList<UsageInterval> list, DateTimeOffset cutoff)
        {
            while (list.First is { } first && first.Value.Until <= cutoff) list.RemoveFirst();
            if (list.First is { Value: var value } node && value.From < cutoff)
                node.Value = value with { From = cutoff };
        }

        Clip(_coverage, cutoff);
        foreach (var (key, list) in _details)
        {
            Clip(list, cutoff);
            if (list.Count == 0) _details.Remove(key);
        }
    }

    internal UsageReport Read(UsagePeriod period, DateOnly today)
    {
        DateOnly first = period switch
        {
            UsagePeriod.Today => today,
            UsagePeriod.Yesterday => today.AddDays(-1),
            UsagePeriod.Week => today.AddDays(-6),
            UsagePeriod.Month => today.AddDays(-29),
            UsagePeriod.All => DateOnly.MinValue,
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };
        var last = period == UsagePeriod.Yesterday ? first : today;
        DateTimeOffset? from = null, until = null;
        long observed = 0, known = 0;
        bool gaps = false;
        var totals = new Dictionary<string, DailyUsage>();
        foreach (var (date, day) in Days)
        {
            if (date < first || date > last) continue;
            if (from == null || from > day.From) from = day.From;
            if (until == null || until < day.Until) until = day.Until;
            gaps |= day.HasGaps;
            observed += day.Observed;
            known += day.KnownFocus;
            foreach (var (key, item) in day.Apps)
            {
                var old = totals.GetValueOrDefault(key);
                totals[key] = new(item.Name, item.Total + old.Total, item.Foreground + old.Foreground,
                    item.Background + old.Background, item.Launches + old.Launches);
            }
        }

        var rows = totals.Select(pair =>
        {
            var item = pair.Value;
            return new UsageRow(item.Name, pair.Key, TimeSpan.FromMilliseconds(item.Total),
                TimeSpan.FromMilliseconds(item.Foreground), TimeSpan.FromMilliseconds(item.Background), item.Launches,
                Details(pair.Key, from!.Value, until!.Value));
        }).OrderByDescending(row => row.Total).ThenBy(row => row.Name).ToArray();
        return new(period, session, from, until, TimeSpan.FromMilliseconds(observed), TimeSpan.FromMilliseconds(known), rows, HasGaps: gaps);
    }

    private UsageInterval[] Details(string key, DateTimeOffset first, DateTimeOffset last)
    {
        if (!_details.TryGetValue(key, out var spans)) return [];
        var result = new List<UsageInterval>();
        var next = spans.First;
        foreach (var window in _coverage)
        {
            if (window.Until <= first || window.From >= last) continue;
            var start = window.From < first ? first : window.From;
            var end = window.Until > last ? last : window.Until;
            while (next != null && next.Value.Until <= start) next = next.Next;
            while (next != null && next.Value.From < end)
            {
                var span = next.Value;
                if (start < span.From) result.Add(window with { From = start, Until = span.From });
                result.Add(span with { From = start > span.From ? start : span.From, Until = span.Until > end ? end : span.Until });
                start = span.Until;
                next = next.Next;
            }
            if (start < end) result.Add(window with { From = start, Until = end });
        }
        return result.ToArray();
    }
}
