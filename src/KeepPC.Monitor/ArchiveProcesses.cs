using System.Text;
using KeepPC.Core;

namespace KeepPC.Monitor;

internal readonly record struct ArchiveEntry(HistoryPoint Point, ProcessBatch Rows, double? CounterSeconds);

internal static class ArchiveProcesses
{
    private const int Fields = 16;
    private const int NewIdentity = 1 << Fields;
    private const int Graphics = 2 << Fields;
    private const int AllFields = NewIdentity - 1;

    private static int Flag(bool? value) => value == null ? 0 : value.Value ? 1 : 2;
    private static bool? Unflag(int value) => (value & 3) switch
    {
        0 => null,
        1 => true,
        2 => false,
        _ => throw new InvalidDataException()
    };

    private static void Values(StoredProcess row, Span<double?> fields)
    {
        ref readonly var counters = ref row.Measurements;
        fields[0] = counters.CpuValue;
        fields[1] = row.WorkingSetMb;
        fields[2] = row.PrivateMemoryMb;
        fields[3] = row.Threads;
        fields[4] = counters.Handles;
        fields[5] = counters.ReadValue;
        fields[6] = counters.WriteValue;
        fields[7] = counters.TotalReadGb;
        fields[8] = row.TotalWriteGb;
        fields[9] = row.Disk;
        fields[10] = row.Traffic is { ReceiveBitsPerSec: not null, SendBitsPerSec: not null } ? null : row.Network;
        fields[11] = row.Traffic?.ReceiveBitsPerSec;
        fields[12] = row.Traffic?.SendBitsPerSec;
        fields[13] = (int?)row.Traffic?.Role;
        var flags = counters.Availability;
        fields[14] = Flag(flags.Cpu) + 4 * Flag(flags.Read) + 16 * Flag(flags.Write);
        fields[15] = counters.GpuBusy;
    }

    private readonly record struct Interval(double Seconds, double Counters, int Cores)
    {
        internal double Expand(long value, int field) => field switch
        {
            0 => value * 100d / TimeSpan.TicksPerSecond / Counters / Cores,
            1 or 2 => value / 10d,
            5 or 6 => value / 1024d / Counters,
            7 or 8 => value / 100d,
            9 => value / Seconds,
            10 or 11 or 12 => value * 8d / Seconds,
            _ => value
        };

        internal void Write(BinaryWriter writer, double? number, int field)
        {
            if (number is not double value)
            {
                writer.Write((byte)0);
                return;
            }
            long integer = (long)Math.Round(value / Expand(1, field));
            if (integer >= 0 && integer < long.MaxValue - 2 && Expand(integer, field) == value)
                writer.Write7BitEncodedInt64(integer + 2);
            else
            {
                writer.Write((byte)1);
                writer.Write(value);
            }
        }

        internal double? Read(BinaryReader reader, int field)
        {
            var integer = reader.Read7BitEncodedInt64();
            if (integer == 0) return null;
            double value = integer == 1 ? reader.ReadDouble() : Expand(integer - 2, field);
            if (integer < 0 || !double.IsFinite(value)) throw new InvalidDataException();
            return value;
        }
    }

    internal static void Write(Stream stream, IReadOnlyList<ArchiveEntry> entries)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        Span<double?> values = stackalloc double?[Fields];
        Span<double?> before = stackalloc double?[Fields];
        ProcessBatch? previous = null;
        Dictionary<int, int> old = [], current = [];
        foreach (var entry in entries)
        {
            var interval = new Interval(entry.Point.Elapsed.TotalSeconds, entry.CounterSeconds ?? 0, entry.Point.Cpu.LogicalProcessors);
            int unchanged = 0;
            for (int i = 0; i < entry.Rows.Count; i++)
            {
                var row = entry.Rows[i];
                current.Add(row.Pid, i);
                Values(row, values);
                int mask = 0;
                if (old.TryGetValue(row.Pid, out int index) && previous![index].Identity == row.Identity)
                {
                    var prior = previous[index];
                    Values(prior, before);
                    for (int field = 0; field < Fields; field++)
                        if (before[field] != values[field]) mask |= 1 << field;
                    if (prior.Gpu != row.Gpu) mask |= Graphics;
                    if (mask == 0 && index == i)
                    {
                        unchanged++;
                        continue;
                    }
                }
                else mask = NewIdentity | AllFields | Graphics;

                writer.Write7BitEncodedInt(unchanged);
                unchanged = 0;
                writer.Write7BitEncodedInt(previous != null && i < previous.Count && previous[i].Pid == row.Pid ? 0 : checked(row.Pid + 1));
                writer.Write7BitEncodedInt(mask);
                if ((mask & NewIdentity) != 0)
                {
                    writer.Write(row.Name);
                    writer.Write(row.Identity.ParentName);
                    writer.Write7BitEncodedInt(row.Identity.ParentPid);
                    writer.Write(row.Identity.ParentAlive);
                    writer.Write(row.StartedAtUtc?.UtcTicks ?? -1);
                }
                for (int field = 0; field < Fields; field++)
                    if ((mask & (1 << field)) != 0) interval.Write(writer, values[field], field);
                if ((mask & Graphics) != 0 && row.Gpu is { } gpu)
                {
                    writer.Write(gpu.Engine);
                    writer.Write7BitEncodedInt(gpu.Adapters.Count);
                    foreach (var pair in gpu.Adapters)
                    {
                        writer.Write(pair.Key);
                        writer.Write(pair.Value);
                    }
                }
            }
            if (unchanged > 0) writer.Write7BitEncodedInt(unchanged);
            previous = entry.Rows;
            (old, current) = (current, old);
            current.Clear();
        }
    }

    private sealed class State
    {
        internal readonly double?[] FieldsData = new double?[Fields];
        internal ProcessLiveEntry Row = null!;
    }

    internal static void Read(Stream stream, ArchiveSample[] samples)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        Dictionary<int, State> old = [], current = [];
        ProcessLiveEntry[] previous = [];
        foreach (var sample in samples)
        {
            var interval = new Interval(sample.Elapsed.TotalSeconds, sample.CounterSeconds ?? 0, sample.Cpu.LogicalProcessors);
            var rows = new List<ProcessLiveEntry>();
            while (rows.Count < sample.ProcessCount)
            {
                int run = reader.Read7BitEncodedInt();
                if (run < 0 || run > sample.ProcessCount - rows.Count || run > 0 && run > previous.Length - rows.Count)
                    throw new InvalidDataException();
                for (int j = 0; j < run; j++)
                {
                    var row = previous[rows.Count];
                    if (!current.TryAdd(row.Pid, old[row.Pid])) throw new InvalidDataException();
                    rows.Add(row);
                }
                if (rows.Count == sample.ProcessCount) break;
                int slot = reader.Read7BitEncodedInt();
                int pid = slot == 0 && rows.Count < previous.Length ? previous[rows.Count].Pid : checked(slot - 1);
                int mask = reader.Read7BitEncodedInt();
                if (pid < 0 || (mask & ~(AllFields | NewIdentity | Graphics)) != 0) throw new InvalidDataException();
                bool fresh = (mask & NewIdentity) != 0;
                if (!old.TryGetValue(pid, out var state) && !fresh) throw new InvalidDataException();
                if (fresh) state = new();
                if (!current.TryAdd(pid, state!)) throw new InvalidDataException();
                if (mask != 0) state!.Row = ReadRow(reader, pid, mask, interval, state);
                rows.Add(state!.Row);
            }
            sample.Processes = previous = rows.ToArray();
            (old, current) = (current, old);
            current.Clear();
        }
        if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException();
    }

    private static ProcessLiveEntry ReadRow(BinaryReader reader, int pid, int mask, Interval interval, State state)
    {
        var before = state.Row;
        string name, parent;
        int parentPid;
        bool alive;
        DateTimeOffset? started;
        if ((mask & NewIdentity) != 0)
        {
            name = reader.ReadString();
            parent = reader.ReadString();
            parentPid = reader.Read7BitEncodedInt();
            alive = reader.ReadBoolean();
            long ticks = reader.ReadInt64();
            started = ticks == -1 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
        else
        {
            name = before.Name;
            parent = before.ParentName;
            parentPid = before.ParentPid;
            alive = before.ParentAlive;
            started = before.StartedAtUtc;
        }
        var values = state.FieldsData;
        for (int field = 0; field < Fields; field++)
            if ((mask & (1 << field)) != 0) values[field] = interval.Read(reader, field);
        double Required(int field) => values[field] ?? throw new InvalidDataException();
        int flags = checked((int)Required(14));
        ProcessGpu? gpu = null;
        if (values[15] is double busy)
        {
            if (busy == 0) gpu = new(0, "");
            else if ((mask & Graphics) == 0) gpu = before?.Gpu ?? throw new InvalidDataException();
            else
            {
                gpu = new(busy, reader.ReadString());
                int adapters = reader.Read7BitEncodedInt();
                if (adapters < 0) throw new InvalidDataException();
                for (int i = 0; i < adapters; i++) gpu.Adapters.Add(reader.ReadString(), reader.ReadDouble());
            }
        }
        return new(pid, parentPid, name, parent, alive, Required(0), Required(1), Required(2),
            checked((int?)values[4]), checked((int)Required(3)), Required(5), Required(6), values[7], values[8])
        {
            StartedAtUtc = started,
            DiskBytesPerSec = values[9],
            NetworkBitsPerSec = values[10],
            Traffic = values[13] is double role ? new(values[11], values[12], (NetworkRole)role) : null,
            HasCpuRate = Unflag(flags),
            HasReadRate = Unflag(flags >> 2),
            HasWriteRate = Unflag(flags >> 4),
            Gpu = gpu
        };
    }
}
