using System.Collections;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

internal sealed class ChartValues : IReadOnlyList<double?>
{
    private const int Page = 64;
    private readonly double?[][] _pages;
    private readonly int _offset;
    private readonly HistoryPoint[] _points;
    private readonly Func<HistoryPoint, double?>? _read;
    private HashSet<int>? _breaks;

    // A continuous run needs no per-point session checks while drawing any of its CPU lines.
    internal Func<int, bool>? BreakBefore => _breaks == null ? null : _breaks.Contains;

    public int Count => _points.Length;
    public double? this[int index]
    {
        get
        {
            if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            int position = _offset + index;
            return _pages[position / Page][position % Page];
        }
    }

    internal int Overlap(HistoryPoint[] points)
    {
        if (ReferenceEquals(_points, points)) return Count;
        int skip = 0;
        while (skip < Count && _points[skip].Sequence < points[0].Sequence) skip++;
        int common = 0;
        while (skip + common < Count && common < points.Length &&
            ReferenceEquals(_points[skip + common], points[common])) common++;
        return skip + common == Count ? common : 0;
    }

    private ChartValues(HistoryPoint[] points, ChartValues? previous, int common, Func<HistoryPoint, double?>? read = null)
    {
        _points = points;
        _read = read;
        int start = previous == null ? 0 : previous._offset + previous.Count - common;
        _offset = start % Page;
        _pages = new double?[(_offset + Count + Page - 1) / Page][];
        int shared = (_offset + common) / Page;
        if (shared > 0) Array.Copy(previous!._pages, start / Page, _pages, 0, shared);
        for (int i = shared; i < _pages.Length; i++) _pages[i] = new double?[Page];
        int tail = (_offset + common) % Page;
        if (tail > 0) Array.Copy(previous!._pages[start / Page + shared], _pages[shared], tail);
    }

    private void SetNew(int index, double? value)
    {
        int position = _offset + index;
        _pages[position / Page][position % Page] = value;
    }

    internal static ChartValues Project(HistoryPoint[] points, Func<HistoryPoint, double?> read, IReadOnlyList<double?>? old)
    {
        var previous = old as ChartValues;
        if (previous?._read != read) previous = null;
        if (ReferenceEquals(previous?._points, points)) return previous;
        int common = previous?.Overlap(points) ?? 0;
        var values = new ChartValues(points, common > 0 ? previous : null, common, read);
        if (common > 0 && previous?._breaks is { } breaks)
        {
            int skip = previous.Count - common;
            foreach (int index in breaks)
                if (index > skip) (values._breaks ??= []).Add(index - skip);
        }
        for (int i = common; i < points.Length; i++)
        {
            values.SetNew(i, read(points[i]));
            if (i > 0 && (points[i].StartsCollectorRun || points[i - 1].SourceSessionId != points[i].SourceSessionId))
                (values._breaks ??= []).Add(i);
        }
        return values;
    }

    internal static ProcessorSeries[] Processors(HistoryPoint[] points, ChartSeries? chart)
    {
        var groups = points[^1].Cpu.Topology?.Groups;
        var series = new Dictionary<(int, int), ProcessorSeries>();
        ProcessorSeries Line(int group, int number, ChartValues values) => new(group, number, values)
        {
            Affinity = groups?.FirstOrDefault(g => g.Contains(group, number))
        };
        int common = 0;
        if (chart?.Processors is { Count: > 0 } previous && previous[0].Values is ChartValues values)
        {
            common = values.Overlap(points);
            if (common > 0)
                foreach (var old in previous)
                {
                    if (old.LastSeen < points[0].Sequence) continue;
                    var line = Line(old.Group, old.Number, new(points, (ChartValues)old.Values, common));
                    line.LastSeen = old.LastSeen;
                    series[(old.Group, old.Number)] = line;
                }
        }
        for (int i = common; i < points.Length; i++)
        {
            foreach (var cpu in points[i].Cpu.Processors)
            {
                var key = (cpu.Group, cpu.Number);
                if (!series.TryGetValue(key, out var line))
                    series[key] = line = Line(cpu.Group, cpu.Number, new(points, null, 0));
                ((ChartValues)line.Values).SetNew(i, cpu.BusyPct);
                line.LastSeen = points[i].Sequence;
            }
        }
        return series.Values.OrderBy(line => line.Group).ThenBy(line => line.Number).ToArray();
    }

    public IEnumerator<double?> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
