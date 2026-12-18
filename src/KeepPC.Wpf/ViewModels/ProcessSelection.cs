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
    private readonly Dictionary<ProcessInstance, string> _alive = [];
    private readonly HashSet<ProcessInstance> _pins = [];
    private const string Baseline = "wpf.processes.baseline";
    private readonly record struct Choice(ProcessInstance Key, string Name);
    private readonly List<Choice> _comparison = [];
    private readonly HashSet<ProcessInstance> _matched = [];
    public int LiveCount => _matched.Count;
    public string Waiting => WaitingNames.Length == 0 ? "" : $"   ·   Ожидаются: {WaitingNames}";
    public string WaitingNames => LiveCount == Count ? "" :
        string.Join(", ", _comparison.Where(c => !_matched.Contains(c.Key)).Select(c => c.Name));
    public int PinCount => _pins.Count;
    public int Count => _comparison.Count;
    public bool Pinned(ProcessLiveEntry entry) => ProcessInstance.From(entry) is { } key && _pins.Contains(key);
    public bool Compared(ProcessInstance key) => _matched.Contains(key);

    public ProcessSelection(ISettingsStore? store)
    {
        _store = store;
        _pins.UnionWith(Read("pins").Select(c => c.Key));
        _comparison.AddRange(Read("compare").DistinctBy(c => c.Key));
    }

    private IEnumerable<Choice> Read(string name)
    {
        foreach (var item in _store?.GetStringValue($"wpf.processes.{name}")?.Split(',') ?? [])
        {
            var parts = item.Split(':', 3);
            if (parts is [var pid, var ticks, ..] && int.TryParse(pid, out int id) && long.TryParse(ticks, out long time))
                yield return new(new(id, time), parts.Length == 3 ? Uri.UnescapeDataString(parts[2]) : "");
        }
    }

    private void Save(string name, IEnumerable<ProcessInstance> keys) =>
        _store?.SetValue($"wpf.processes.{name}", string.Join(',', keys.Select(p => $"{p.Pid}:{p.Started}")));

    public void Reconcile(IReadOnlyList<ProcessLiveEntry> entries)
    {
        if (_pins.Count == 0 && Count == 0) return;
        _alive.Clear();
        foreach (var entry in entries)
            if (ProcessInstance.From(entry) is { } key) _alive[key] = entry.Name;
        if (_pins.RemoveWhere(key => !_alive.ContainsKey(key)) > 0) Save("pins", _pins);
        _matched.Clear();
        bool changed = false;
        for (int i = _comparison.Count - 1; i >= 0; i--)
        {
            var choice = _comparison[i];
            if (_alive.TryGetValue(choice.Key, out var name))
            {
                _matched.Add(choice.Key);
                if (choice.Name.Length == 0 && name.Length > 0)
                {
                    _comparison[i] = choice with { Name = name };
                    changed = true;
                }
            }
            else if (choice.Name.Length == 0)
            {
                // Older profiles only identify the original instance.
                _comparison.RemoveAt(i);
                changed = true;
            }
        }
        for (int i = 0; i < _comparison.Count && LiveCount < Count; i++)
        {
            var choice = _comparison[i];
            if (_matched.Contains(choice.Key)) continue;
            if (_comparison.Any(other => other.Key != choice.Key && SameName(other.Name, choice.Name))) continue;
            ProcessLiveEntry? candidate = null;
            foreach (var entry in entries)
            {
                if (!SameName(entry.Name, choice.Name)) continue;
                if (candidate != null) { candidate = null; break; }
                candidate = entry;
            }
            if (candidate == null || ProcessInstance.From(candidate) is not { } key) continue;
            Replace(i, key, candidate.Name);
            changed = true;
        }
        if (changed) SaveComparison();
        _alive.Clear();
    }

    public void TogglePin(ProcessInstance key)
    {
        if (!_pins.Remove(key)) _pins.Add(key);
        Save("pins", _pins);
    }

    private static bool SameName(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private void SaveComparison() =>
        _store?.SetValue("wpf.processes.compare", string.Join(',', _comparison.Select(c =>
            $"{c.Key.Pid}:{c.Key.Started}:{Uri.EscapeDataString(c.Name)}")));

    private void Replace(int index, ProcessInstance key, string name)
    {
        var old = _comparison[index].Key;
        if (_store?.GetStringValue(Baseline) == $"{old.Pid}:{old.Started}")
            _store.SetValue(Baseline, $"{key.Pid}:{key.Started}");
        _comparison[index] = new(key, name);
        _matched.Add(key);
    }

    public void ToggleComparison(ProcessInstance key, string name)
    {
        if (_matched.Remove(key))
        {
            _comparison.RemoveAll(c => c.Key == key);
            if (_store?.GetStringValue(Baseline) == $"{key.Pid}:{key.Started}") _store.SetValue(Baseline, "");
        }
        else
        {
            int waiting = _comparison.FindIndex(c => !_matched.Contains(c.Key) && SameName(c.Name, name));
            if (waiting >= 0) Replace(waiting, key, name);
            else
            {
                _comparison.Add(new(key, name));
                _matched.Add(key);
            }
        }
        SaveComparison();
    }

    internal IEnumerable<ComparisonMember> Members => _comparison.Select(c => new ComparisonMember(c.Key, c.Name, _matched.Contains(c.Key)));

    internal bool Edit(ProcessInstance key, ProcessLiveEntry? replacement)
    {
        int index = _comparison.FindIndex(c => c.Key == key);
        if (index < 0) return false;
        if (replacement == null)
        {
            _comparison.RemoveAt(index);
            if (_store?.GetStringValue(Baseline) == $"{key.Pid}:{key.Started}") _store.SetValue(Baseline, "");
        }
        else
        {
            if (ProcessInstance.From(replacement) is not { } target || _comparison.Any(c => c.Key == target)) return false;
            Replace(index, target, replacement.Name);
        }
        _matched.Remove(key);
        SaveComparison();
        return true;
    }

    public void Clear()
    {
        _comparison.Clear();
        _matched.Clear();
        _store?.SetValue(Baseline, "");
        SaveComparison();
    }

    public ProcessLiveEntry[] Selected(IReadOnlyList<ProcessLiveEntry> entries) =>
        _comparison.Where(c => _matched.Contains(c.Key))
            .Select(c => entries.First(e => ProcessInstance.From(e) == c.Key)).ToArray();
}
