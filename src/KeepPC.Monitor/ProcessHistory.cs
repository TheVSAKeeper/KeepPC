using System.Collections;
using System.Runtime.CompilerServices;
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
    private Dictionary<int, int> _previous = [];
    private Dictionary<int, int> _current = [];
    private ProcessBatch? _last;
    private (ProcessIdentity Identity, int Match)[] _pending = [];

    internal ProcessBatch Pack(IReadOnlyList<ProcessLiveEntry> entries)
    {
        if (_pending.Length < entries.Count) _pending = new (ProcessIdentity, int)[entries.Count];
        int changed = entries.Count;
        bool compactMemory = true;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            compactMemory = compactMemory && FitsTenths(entry.WorkingSetMb) && FitsTenths(entry.PrivateMemoryMb);
            _current[entry.Pid] = i;
            if (_previous.TryGetValue(entry.Pid, out int index) && _last![index].Identity.Matches(entry))
            {
                var previous = _last[index];
                bool same = previous.Measurements.Matches(entry);
                if (same) changed--;
                _pending[i] = (previous.Identity, same ? index : -1);
            }
            else
                _pending[i] = (new(entry.Pid, entry.ParentPid, entry.Name, entry.ParentName, entry.ParentAlive, entry.StartedAtUtc), -1);
        }

        _last = new ProcessBatch(entries, _pending, changed, compactMemory, _last);
        Array.Clear(_pending, 0, entries.Count);
        (_current, _previous) = (_previous, _current);
        _current.Clear();
        return _last;
    }

    // WindowsSampler rounds to tenths of a MiB. Keep the original doubles if any value would change.
    private static bool FitsTenths(double value) => !double.IsNegative(value) && value <= int.MaxValue / 10d
        && (int)(value * 10) / 10d == value;

    internal void Clear()
    {
        _previous.Clear();
        _last = null;
    }
}

internal sealed class ProcessBatch : IReadOnlyList<StoredProcess>
{
    private sealed class SharedMeasurements(ProcessMeasurements value)
    {
        internal readonly ProcessMeasurements Value = value;
    }

    private readonly ProcessMeasurements[]? _inline;
    private readonly SharedMeasurements?[]? _shared;
    private readonly (int WorkingSet, int Private)[]? _memoryTenths;
    private readonly (double WorkingSet, double Private)[]? _memoryExact;
    private readonly int _offset;

    internal ProcessBatch(IReadOnlyList<ProcessLiveEntry> entries, ReadOnlySpan<(ProcessIdentity Identity, int Match)> pending,
        int changed, bool compactMemory, ProcessBatch? previous)
    {
        Count = entries.Count;
        if (compactMemory) _memoryTenths = new (int, int)[Count];
        else _memoryExact = new (double, double)[Count];
        // On x64 a separate object also needs the sync block and method table pointer.
        long perChange = Unsafe.SizeOf<ProcessMeasurements>() + 2 * IntPtr.Size;
        long savedPerRow = Unsafe.SizeOf<ProcessMeasurements>() - IntPtr.Size;
        if (changed * perChange >= Count * savedPerRow)
        {
            _inline = new ProcessMeasurements[Count];
            for (int i = 0; i < Count; i++)
            {
                var entry = entries[i];
                _inline[i] = new(pending[i].Identity, entry);
                StoreMemory(i, entry);
            }
            return;
        }

        _shared = new SharedMeasurements?[Count];
        // Borrow a matching slot for one step only. Never link batches or retain a chain of expired samples.
        if (previous?._shared == null) _inline = previous?._inline;
        for (int i = 0; i < Count; i++)
        {
            var entry = entries[i];
            var (identity, match) = pending[i];
            var counters = match >= 0 ? previous!._shared?[match] : null;
            if (_inline == null || match != i) counters ??= new(new(identity, entry));
            _shared[i] = counters;
            StoreMemory(i, entry);
        }
    }

    private void StoreMemory(int index, ProcessLiveEntry entry)
    {
        if (_memoryTenths != null)
            _memoryTenths[index] = ((int)(entry.WorkingSetMb * 10), (int)(entry.PrivateMemoryMb * 10));
        else _memoryExact![index] = (entry.WorkingSetMb, entry.PrivateMemoryMb);
    }

    private ProcessBatch(ProcessBatch source, int index)
    {
        _inline = source._inline;
        _shared = source._shared;
        _memoryExact = source._memoryExact;
        _memoryTenths = source._memoryTenths;
        _offset = source._offset + index;
        Count = index < source.Count ? 1 : 0;
    }

    internal ProcessBatch ForPid(int pid)
    {
        int index = 0;
        while (index < Count && this[index].Pid != pid) index++;
        return new(this, index);
    }

    public int Count { get; }
    public StoredProcess this[int index] => (uint)index < Count ? new(this, _offset + index)
        : throw new ArgumentOutOfRangeException(nameof(index));
    internal ref readonly ProcessMeasurements Measurements(int index)
    {
        if (_shared?[index] is { } counters) return ref counters.Value;
        return ref _inline![index];
    }

    internal double WorkingSet(int index) => _memoryTenths != null ? _memoryTenths[index].WorkingSet / 10d : _memoryExact![index].WorkingSet;
    internal double PrivateMemory(int index) => _memoryTenths != null ? _memoryTenths[index].Private / 10d : _memoryExact![index].Private;

    public IEnumerator<StoredProcess> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal readonly struct StoredProcess(ProcessBatch batch, int index) : IProcessDiagnostics
{
    internal ref readonly ProcessMeasurements Measurements => ref batch.Measurements(index);
    internal ProcessIdentity Identity => Measurements.Identity;
    internal ProcessGpu? Gpu => Measurements.Gpu;
    internal NetworkTraffic? Traffic => Measurements.Traffic;
    public int Pid => Identity.Pid;
    public string Name => Identity.Name;
    public DateTimeOffset? StartedAtUtc => Identity.StartedAtUtc;
    public int Threads => Measurements.Threads;
    public double WorkingSetMb => batch.WorkingSet(index);
    public double PrivateMemoryMb => batch.PrivateMemory(index);
    public double? CpuRate => Measurements.CpuRate;
    public double? WriteRate => Measurements.WriteRate;
    public double? TotalWriteGb => Measurements.TotalWriteGb;
    internal double? IoRate => Measurements.IoRate;
    internal double? Disk => Measurements.Disk;
    internal double? Network => Measurements.Network;

    internal ProcessLiveEntry Restore() => Measurements.Restore(WorkingSetMb, PrivateMemoryMb);
}

internal readonly struct ProcessMeasurements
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
    internal double? ReadRate => _availability.ReadRate(_read);
    internal double CpuValue => _cpu;
    internal double ReadValue => _read;
    internal double WriteValue => _write;
    internal ProcessRateAvailability Availability => _availability;
    internal double? TotalReadGb => _present.HasFlag(Present.Read) ? _totalRead : null;
    internal int? Handles => _present.HasFlag(Present.Handles) ? _handles : null;
    internal double? GpuBusy => _present.HasFlag(Present.GpuIdle) ? 0 : Gpu?.Busy;
    public double? WriteRate => _availability.WriteRate(_write);
    public double? TotalWriteGb => _present.HasFlag(Present.Write) ? _totalWrite : null;
    internal double? IoRate => _availability.IoRate(_read, _write);
    internal double? Disk => _present.HasFlag(Present.Disk) ? _disk : null;
    internal double? Network => _network?.TotalBitsPerSec;
    internal double? ApplicationNetwork => Traffic?.IsRelay == true ? null : Network;
    internal bool HasNetworkActivity => Network > 0 || Traffic?.IsRelay == true;

    internal bool Matches(ProcessLiveEntry entry) =>
        _cpu == entry.CpuPct && _read == entry.ReadKbPerSec && _write == entry.WriteKbPerSec &&
        Threads == entry.Threads && _handles == entry.Handles.GetValueOrDefault() &&
        _totalRead == entry.TotalReadGb.GetValueOrDefault() && _totalWrite == entry.TotalWriteGb.GetValueOrDefault() &&
        _disk == entry.DiskBytesPerSec.GetValueOrDefault() && _present == Presence(entry) &&
        _availability == entry.Availability && Network == entry.NetworkBitsPerSec &&
        Traffic == entry.Traffic && ReferenceEquals(Gpu, ActiveGpu(entry));

    private static ProcessGpu? ActiveGpu(ProcessLiveEntry entry) => entry.Gpu is { Busy: > 0 } gpu ? gpu : null;

    internal ProcessMeasurements(ProcessIdentity identity, ProcessLiveEntry entry)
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
        _cpu, workingSetMb, privateMemoryMb, Handles,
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
