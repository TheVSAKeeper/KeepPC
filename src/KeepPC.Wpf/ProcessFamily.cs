using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal sealed record ProcessFamily(Guid SessionId, string[] Parents, string[] Children, string? ParentName)
{
    internal static string? Origin(ProcessLiveEntry entry, string? purpose)
    {
        if (entry.ParentPid <= 0 || entry.ParentPid == entry.Pid) return purpose;
        var source = entry.ParentAlive && entry.StartedAtUtc.HasValue && entry.ParentName.Length > 0
            ? $"От {entry.ParentName}" : $"Родитель · PID {entry.ParentPid}";
        return purpose == null ? source : $"{purpose} · {source}";
    }

    internal static ProcessFamily From(ProcessLiveEntry entry, ProcessLiveEntry[] snapshot, ProcessReport period)
    {
        if (ProcessInstance.From(entry) is not { } key) return new(period.SessionId, [], [], null);
        var launches = period.Rows.Where(r => r.Pid.HasValue && r.StartedAtUtc.HasValue)
            .ToDictionary(r => new ProcessInstance(r.Pid!.Value, r.StartedAtUtc!.Value.UtcTicks));
        var seen = new HashSet<ProcessInstance> { key };
        var parents = new List<string>();
        string? direct = null;
        while (launches.TryGetValue(key, out var item) && item.ParentPid is > 0 &&
            item.ParentStartedAtUtc is { } time && time.UtcTicks <= key.Started && item.ParentName is { } name)
        {
            key = new(item.ParentPid.Value, time.UtcTicks);
            if (!seen.Add(key)) break;
            direct ??= name;
            parents.Add($"{name}  ·  PID {key.Pid}");
        }
        parents.Reverse();
        var children = snapshot.Where(p => p.ParentPid == entry.Pid && p.ParentAlive && p.Pid != entry.Pid &&
                p.ParentName == entry.Name && p.StartedAtUtc >= entry.StartedAtUtc)
            .Select(p => $"{p.Name}  ·  PID {p.Pid}").ToArray();
        return new(period.SessionId, parents.ToArray(), children, direct);
    }
}
