using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks.Probes;

// Compare consecutive observations by launch. A row can change its memory without
// changing the counter object that ProcessHistory can reuse.
internal sealed class ProcessTransitions
{
    private readonly Dictionary<int, StoredProcess> _previous = [];
    private bool _initial = true;

    public long Appeared { get; private set; }
    public long ReusedPid { get; private set; }
    public long UnknownStart { get; private set; }
    public long SameLaunch { get; private set; }
    public long MetadataChanged { get; private set; }
    public long MemoryChanged { get; private set; }
    public long CountersChanged { get; private set; }
    public long CpuComparable { get; private set; }
    public long CpuChanged { get; private set; }
    public long CpuAlone { get; private set; }
    public long CpuAvailabilityChanged { get; private set; }

    internal void Observe(IReadOnlyList<ProcessLiveEntry> entries, ProcessBatch packed)
    {
        if (!_initial)
            foreach (var entry in entries) Compare(entry);
        _initial = false;
        _previous.Clear();
        for (int i = 0; i < packed.Count; i++) _previous.Add(packed[i].Pid, packed[i]);
    }

    private void Compare(ProcessLiveEntry entry)
    {
        if (!_previous.TryGetValue(entry.Pid, out var previous)) { Appeared++; return; }
        if (previous.StartedAtUtc == null || entry.StartedAtUtc == null) { UnknownStart++; return; }
        if (previous.StartedAtUtc != entry.StartedAtUtc) { ReusedPid++; return; }
        SameLaunch++;
        if (previous.WorkingSetMb != entry.WorkingSetMb || previous.PrivateMemoryMb != entry.PrivateMemoryMb)
            MemoryChanged++;
        bool sameIdentity = previous.Identity.Matches(entry);
        if (!sameIdentity) MetadataChanged++;
        if (!sameIdentity || !previous.Measurements.Matches(entry)) CountersChanged++;
        if (previous.CpuRate.HasValue != entry.CpuRate.HasValue) CpuAvailabilityChanged++;
        if (previous.CpuRate is not double oldCpu || entry.CpuRate is not double cpu) return;
        CpuComparable++;
        if (oldCpu == cpu) return;
        CpuChanged++;
        if (sameIdentity && previous.Measurements.Matches(entry with { CpuPct = oldCpu })) CpuAlone++;
    }
}
