using KeepPC.Core;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public readonly record struct ProcessInstance(int Pid, long Started)
{
    internal static ProcessInstance? From(ProcessLiveEntry entry) =>
        entry.StartedAtUtc is { } time ? new(entry.Pid, time.UtcTicks) : null;
}

public sealed record ComparisonValue(string Text, bool Highest);
public sealed record ComparisonLine(string Title, IReadOnlyList<ComparisonValue> Values);

internal sealed class ProcessSelection
{
    private readonly ISettingsStore? _store;
    private readonly HashSet<ProcessInstance> _alive = [];
    private readonly HashSet<ProcessInstance> _pins = [];
    private readonly List<ProcessInstance> _comparison = [];
    public int PinCount => _pins.Count;
    public int Count => _comparison.Count;
    public bool Pinned(ProcessLiveEntry entry) => ProcessInstance.From(entry) is { } key && _pins.Contains(key);
    public bool Compared(ProcessInstance key) => _comparison.Contains(key);

    public ProcessSelection(ISettingsStore? store)
    {
        _store = store;
        _pins.UnionWith(Read("pins"));
        _comparison.AddRange(Read("compare").Distinct());
    }

    private IEnumerable<ProcessInstance> Read(string name)
    {
        foreach (var item in _store?.GetStringValue($"wpf.processes.{name}")?.Split(',') ?? [])
        {
            if (item.Split(':') is [var pid, var ticks] && int.TryParse(pid, out int id) && long.TryParse(ticks, out long time))
                yield return new(id, time);
        }
    }

    private void Save(string name, IEnumerable<ProcessInstance> keys) =>
        _store?.SetValue($"wpf.processes.{name}", string.Join(',', keys.Select(p => $"{p.Pid}:{p.Started}")));

    public void Reconcile(IReadOnlyList<ProcessLiveEntry> entries)
    {
        if (_pins.Count == 0 && Count == 0) return;
        _alive.Clear();
        foreach (var entry in entries)
            if (ProcessInstance.From(entry) is { } key) _alive.Add(key);
        if (_pins.RemoveWhere(key => !_alive.Contains(key)) > 0) Save("pins", _pins);
        if (_comparison.RemoveAll(key => !_alive.Contains(key)) > 0) Save("compare", _comparison);
        _alive.Clear();
    }

    public void TogglePin(ProcessInstance key)
    {
        if (!_pins.Remove(key)) _pins.Add(key);
        Save("pins", _pins);
    }

    public void ToggleComparison(ProcessInstance key)
    {
        if (!_comparison.Remove(key)) _comparison.Add(key);
        Save("compare", _comparison);
    }

    public void Clear()
    {
        _comparison.Clear();
        Save("compare", _comparison);
    }

    public IReadOnlyList<ComparisonLine> Build(IReadOnlyList<ProcessLiveEntry> entries)
    {
        var selected = _comparison.Select(key => entries.FirstOrDefault(e => ProcessInstance.From(e) == key))
            .OfType<ProcessLiveEntry>().ToArray();
        ComparisonLine Metric(string title, Func<ProcessLiveEntry, double?> read, Func<double, string> format)
        {
            var values = selected.Select(read).ToArray();
            var max = values.Max();
            bool distinct = max > values.Min();
            return new(title, values.Select(value => new ComparisonValue(value is double n ? format(n) : "—",
                distinct && value == max)).ToArray());
        }
        return
        [
            new("Процесс", selected.Select(e => new ComparisonValue(e.Name, false)).ToArray()),
            new("PID", selected.Select(e => new ComparisonValue(e.Pid.ToString(), false)).ToArray()),
            Metric("ЦП", e => e.HasCpuRate == true ? e.CpuPct : null, n => $"{n:0.#} %"),
            Metric("ОЗУ", e => e.WorkingSetMb, n => $"{n:N1} МБ"),
            Metric("Чтение", e => e.HasReadRate == true ? e.ReadKbPerSec * 1024 : null, n => ProcessRate.Bytes(n)),
            Metric("Запись", e => e.HasWriteRate == true ? e.WriteKbPerSec * 1024 : null, n => ProcessRate.Bytes(n)),
            Metric("GPU", e => e.Gpu?.Busy, n => $"{n:0.#} %"),
            Metric("Дескрипторы", e => e.Handles, n => n.ToString("N0")),
            Metric("Потоки", e => e.Threads, n => n.ToString("N0"))
        ];
    }
}
