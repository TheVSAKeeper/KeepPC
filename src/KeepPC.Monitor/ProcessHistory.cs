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
    private Dictionary<int, ProcessMeasurements> _previous = [];
    private Dictionary<int, ProcessMeasurements> _current = [];

    internal StoredProcess[] Pack(IReadOnlyList<ProcessLiveEntry> entries)
    {
        var rows = new StoredProcess[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            _previous.TryGetValue(entry.Pid, out var previous);
            var measurements = ProcessMeasurements.Capture(entry, previous);
            _current[entry.Pid] = measurements;
            rows[i] = new(measurements, entry.WorkingSetMb, entry.PrivateMemoryMb);
        }
        (_current, _previous) = (_previous, _current);
        _current.Clear();
        return rows;
    }

    internal void Clear() => _previous.Clear();
}

internal readonly struct StoredProcess(ProcessMeasurements measurements, double workingSetMb, double privateMemoryMb) : IProcessDiagnostics
{
    internal ProcessIdentity Identity => measurements.Identity;
    internal ProcessGpu? Gpu => measurements.Gpu;
    internal NetworkTraffic? Traffic => measurements.Traffic;
    public int Pid => Identity.Pid;
    public string Name => Identity.Name;
    public DateTimeOffset? StartedAtUtc => Identity.StartedAtUtc;
    public int Threads => measurements.Threads;
    public double WorkingSetMb { get; } = workingSetMb;
    public double PrivateMemoryMb { get; } = privateMemoryMb;
    public double? CpuRate => measurements.CpuRate;
    public double? WriteRate => measurements.WriteRate;
    public double? TotalWriteGb => measurements.TotalWriteGb;
    internal double? IoRate => measurements.IoRate;
    internal double? Disk => measurements.Disk;
    internal double? Network => measurements.Network;

    internal ProcessLiveEntry Restore() => measurements.Restore(WorkingSetMb, PrivateMemoryMb);
}

internal sealed class ProcessMeasurements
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
    private static readonly NetworkTraffic IdleTotal = new(null, null) { TotalBitsPerSec = 0 };

    internal ProcessIdentity Identity { get; }
    internal ProcessGpu? Gpu { get; }
    private readonly NetworkTraffic? _network;
    internal NetworkTraffic? Traffic => _present.HasFlag(Present.Network) ? _network : null;
    public int Threads { get; }
    private readonly double _cpu, _read, _write, _totalRead, _totalWrite, _disk;
    private readonly int _handles;
    private readonly ProcessRateAvailability _availability;
    private readonly Present _present;

    public double? CpuRate => _availability.CpuRate(_cpu);
    public double? WriteRate => _availability.WriteRate(_write);
    public double? TotalWriteGb => _present.HasFlag(Present.Write) ? _totalWrite : null;
    internal double? IoRate => _availability.IoRate(_read, _write);
    internal double? Disk => _present.HasFlag(Present.Disk) ? _disk : null;
    internal double? Network => _network?.TotalBitsPerSec;

    internal static ProcessMeasurements Capture(ProcessLiveEntry entry, ProcessMeasurements? previous)
    {
        if (previous == null || !previous.Identity.Matches(entry))
            return new(new(entry.Pid, entry.ParentPid, entry.Name, entry.ParentName, entry.ParentAlive, entry.StartedAtUtc), entry);
        return previous.Matches(entry) ? previous : new(previous.Identity, entry);
    }

    private bool Matches(ProcessLiveEntry entry) =>
        _cpu == entry.CpuPct && _read == entry.ReadKbPerSec && _write == entry.WriteKbPerSec &&
        Threads == entry.Threads && _handles == entry.Handles.GetValueOrDefault() &&
        _totalRead == entry.TotalReadGb.GetValueOrDefault() && _totalWrite == entry.TotalWriteGb.GetValueOrDefault() &&
        _disk == entry.DiskBytesPerSec.GetValueOrDefault() && _present == Presence(entry) &&
        _availability == entry.Availability && Network == entry.NetworkBitsPerSec &&
        Traffic == entry.Traffic && ReferenceEquals(Gpu, ActiveGpu(entry));

    private static ProcessGpu? ActiveGpu(ProcessLiveEntry entry) => entry.Gpu is { Busy: > 0 } gpu ? gpu : null;

    private ProcessMeasurements(ProcessIdentity identity, ProcessLiveEntry entry)
    {
        Identity = identity;
        Gpu = ActiveGpu(entry);
        _network = entry.Traffic;
        if (_network?.TotalBitsPerSec == null && entry.NetworkBitsPerSec is double total)
            _network = _network == null && total == 0 ? IdleTotal :
                new(null, null, _network?.Role ?? NetworkRole.None) { TotalBitsPerSec = total };
        Threads = entry.Threads;
        _handles = entry.Handles.GetValueOrDefault();
        _cpu = entry.CpuPct;
        _read = entry.ReadKbPerSec;
        _write = entry.WriteKbPerSec;
        _totalRead = entry.TotalReadGb.GetValueOrDefault();
        _totalWrite = entry.TotalWriteGb.GetValueOrDefault();
        _disk = entry.DiskBytesPerSec.GetValueOrDefault();
        _availability = entry.Availability;
        _present = Presence(entry);
    }

    private static Present Presence(ProcessLiveEntry entry) =>
        (entry.Handles.HasValue ? Present.Handles : Present.None)
        | (entry.TotalReadGb.HasValue ? Present.Read : Present.None)
        | (entry.TotalWriteGb.HasValue ? Present.Write : Present.None)
        | (entry.DiskBytesPerSec.HasValue ? Present.Disk : Present.None)
        | (entry.Traffic != null ? Present.Network : Present.None)
        | (entry.Gpu is { Busy: 0 } ? Present.GpuIdle : Present.None);

    internal ProcessLiveEntry Restore(double workingSetMb, double privateMemoryMb) => new(
        Identity.Pid, Identity.ParentPid, Identity.Name, Identity.ParentName, Identity.ParentAlive,
        _cpu, workingSetMb, privateMemoryMb, _present.HasFlag(Present.Handles) ? _handles : null,
        Threads, _read, _write, _present.HasFlag(Present.Read) ? _totalRead : null, TotalWriteGb)
    {
        StartedAtUtc = Identity.StartedAtUtc,
        Gpu = _present.HasFlag(Present.GpuIdle) ? IdleGpu : Gpu,
        DiskBytesPerSec = Disk,
        NetworkBitsPerSec = Network,
        Traffic = Traffic,
        HasCpuRate = _availability.Cpu,
        HasReadRate = _availability.Read,
        HasWriteRate = _availability.Write
    };
}
