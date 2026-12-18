using KeepPC.Core;

namespace KeepPC.Monitor;

internal sealed record ProcessIdentity(int Pid, int ParentPid, string Name, string ParentName,
    bool ParentAlive, DateTimeOffset? StartedAtUtc)
{
    internal bool Matches(ProcessLiveEntry entry) =>
        Pid == entry.Pid && StartedAtUtc is { } start && entry.StartedAtUtc is { } current && start.EqualsExact(current)
        && ParentPid == entry.ParentPid && ParentAlive == entry.ParentAlive && Name == entry.Name && ParentName == entry.ParentName;
}

internal sealed class ProcessHistory
{
    private Dictionary<int, ProcessIdentity> _previous = [];
    private Dictionary<int, ProcessIdentity> _current = [];

    internal StoredProcess[] Pack(IReadOnlyList<ProcessLiveEntry> entries)
    {
        var rows = new StoredProcess[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!_previous.TryGetValue(entry.Pid, out var identity) || !identity.Matches(entry))
                identity = new(entry.Pid, entry.ParentPid, entry.Name, entry.ParentName, entry.ParentAlive, entry.StartedAtUtc);
            _current[entry.Pid] = identity;
            rows[i] = new(identity, entry);
        }
        (_current, _previous) = (_previous, _current);
        _current.Clear();
        return rows;
    }

    internal void Clear() => _previous.Clear();
}

internal readonly struct StoredProcess : IProcessDiagnostics
{
    [Flags]
    private enum Present : byte
    {
        None = 0,
        Handles = 1,
        Read = 2,
        Write = 4,
        Disk = 8,
        Network = 16,
        GpuIdle = 32
    }

    private static readonly ProcessGpu IdleGpu = new(0, "");

    internal ProcessIdentity Identity { get; }
    internal ProcessGpu? Gpu { get; }
    public int Pid => Identity.Pid;
    public string Name => Identity.Name;
    public DateTimeOffset? StartedAtUtc => Identity.StartedAtUtc;
    public int Threads { get; }
    public double WorkingSetMb { get; }
    public double PrivateMemoryMb { get; }
    private readonly double _cpu, _read, _write, _totalRead, _totalWrite, _disk, _network;
    private readonly int _handles;
    private readonly ProcessRateAvailability _availability;
    private readonly Present _present;

    public double? CpuRate => _availability.CpuRate(_cpu);
    public double? WriteRate => _availability.WriteRate(_write);
    public double? TotalWriteGb => _present.HasFlag(Present.Write) ? _totalWrite : null;
    internal double? IoRate => _availability.IoRate(_read, _write);
    internal double? Disk => _present.HasFlag(Present.Disk) ? _disk : null;
    internal double? Network => _present.HasFlag(Present.Network) ? _network : null;

    internal StoredProcess(ProcessIdentity identity, ProcessLiveEntry entry)
    {
        Identity = identity;
        Gpu = entry.Gpu is { Busy: > 0 } gpu ? gpu : null;
        Threads = entry.Threads;
        WorkingSetMb = entry.WorkingSetMb;
        PrivateMemoryMb = entry.PrivateMemoryMb;
        _handles = entry.Handles.GetValueOrDefault();
        _cpu = entry.CpuPct;
        _read = entry.ReadKbPerSec;
        _write = entry.WriteKbPerSec;
        _totalRead = entry.TotalReadGb.GetValueOrDefault();
        _totalWrite = entry.TotalWriteGb.GetValueOrDefault();
        _disk = entry.DiskBytesPerSec.GetValueOrDefault();
        _network = entry.NetworkBitsPerSec.GetValueOrDefault();
        _availability = entry.Availability;
        _present = (entry.Handles.HasValue ? Present.Handles : Present.None)
            | (entry.TotalReadGb.HasValue ? Present.Read : Present.None)
            | (entry.TotalWriteGb.HasValue ? Present.Write : Present.None)
            | (entry.DiskBytesPerSec.HasValue ? Present.Disk : Present.None)
            | (entry.NetworkBitsPerSec.HasValue ? Present.Network : Present.None)
            | (entry.Gpu is { Busy: 0 } ? Present.GpuIdle : Present.None);
    }

    internal ProcessLiveEntry Restore() => new(Pid, Identity.ParentPid, Name, Identity.ParentName,
        Identity.ParentAlive, _cpu, WorkingSetMb, PrivateMemoryMb, _present.HasFlag(Present.Handles) ? _handles : null,
        Threads, _read, _write, _present.HasFlag(Present.Read) ? _totalRead : null, TotalWriteGb)
    {
        StartedAtUtc = StartedAtUtc,
        Gpu = _present.HasFlag(Present.GpuIdle) ? IdleGpu : Gpu,
        DiskBytesPerSec = Disk,
        NetworkBitsPerSec = Network,
        HasCpuRate = _availability.Cpu,
        HasReadRate = _availability.Read,
        HasWriteRate = _availability.Write
    };
}
