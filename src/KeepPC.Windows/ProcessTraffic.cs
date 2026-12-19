using KeepPC.Core;

namespace KeepPC.Windows;

internal sealed class ProcessTraffic
{
    private readonly NetworkRules _rules = new();
    private readonly LoopbackListeners _listeners = new();
    private readonly HashSet<int> _relays = [];
    private readonly Dictionary<int, NetworkRole> _overrides = [];
    private NetworkEvents? _events;
    private double _seconds;

    internal NetworkAccounting Update(NetworkSource source, NetworkEvents events, double seconds,
        Dictionary<int, ProcessSnapshot> previous, Dictionary<int, ProcessSnapshot> current,
        IReadOnlyList<TunnelOwner> tunnels)
    {
        _relays.Clear();
        _overrides.Clear();
        _rules.Refresh(current);
        if (tunnels.Count != 0)
        {
            foreach (var owner in tunnels)
                if (current.TryGetValue(owner.Pid, out var process) && owner.Matches(process.Counters.Creation))
                    _relays.Add(owner.Pid);
        }
        foreach (var (pid, process) in current)
        {
            var role = _rules.Get(pid, process.Name, process.Counters.Creation);
            if (role == NetworkRole.None) continue;
            _overrides[pid] = role;
            if (role == NetworkRole.ManualRelay) _relays.Add(pid);
        }
        _listeners.Refresh(events.HasLocalTraffic, events.HasUdp, _relays);
        foreach (var (pid, role) in _overrides)
            if (role == NetworkRole.ManualApplication) _relays.Remove(pid);

        _seconds = seconds;
        _events = source == NetworkSource.Events && seconds > 0 ? events : null;
        if (_events == null) return new(source, null);
        events.IncludeClients(_listeners, _relays);
        TrafficBytes unassigned = default;
        foreach (var (pid, bytes) in events.External)
        {
            if (!current.TryGetValue(pid, out var now) || !previous.TryGetValue(pid, out var before)
                || !SameLifetime(before, now)) unassigned.Add(bytes);
        }
        return new(source, unassigned.Rate(seconds));
    }

    private static bool SameLifetime(ProcessSnapshot? before, ProcessSnapshot now) =>
        now.Counters.Creation > 0 && before?.Counters.Creation == now.Counters.Creation;

    internal NetworkTraffic? Read(int pid, ProcessSnapshot? before, ProcessSnapshot now)
    {
        var role = _overrides.GetValueOrDefault(pid);
        if (role == NetworkRole.None && _relays.Contains(pid)) role = NetworkRole.AutomaticRelay;
        if (_events == null || !SameLifetime(before, now))
            return role == NetworkRole.None ? null : new(null, null, role);
        return _events.External.GetValueOrDefault(pid).Rate(_seconds, role);
    }
}
