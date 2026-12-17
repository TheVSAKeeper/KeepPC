using KeepPC.Core;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public readonly record struct ProcessInstance(int Pid, long Started)
{
    internal static ProcessInstance? From(ProcessLiveEntry entry) =>
        entry.StartedAtUtc is { } time ? new(entry.Pid, time.UtcTicks) : null;
}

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

    public ProcessLiveEntry[] Selected(IReadOnlyList<ProcessLiveEntry> entries) =>
        _comparison.Select(key => entries.FirstOrDefault(e => ProcessInstance.From(e) == key))
            .OfType<ProcessLiveEntry>().ToArray();
}
