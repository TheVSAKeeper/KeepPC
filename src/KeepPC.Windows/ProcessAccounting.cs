using System.Diagnostics;
using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Windows;

public readonly record struct ProcessAccounting(long Created, ulong? Disk, ulong? Network, ulong Cycles, bool Suspended)
{
    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int info, [Out] byte[]? data, int length, out int used);

    // Native x64 SYSTEM_EXTENDED_PROCESS_INFORMATION and its trailing extension (phnt/ntexapi.h).
    public (double? Disk, double? Network) Since(ProcessAccounting previous, long creation, double seconds)
    {
        if (creation <= 0 || Created != creation || previous.Created != creation || seconds <= 0) return default;
        return (Disk >= previous.Disk ? (Disk - previous.Disk) / seconds : null,
            Network >= previous.Network ? (Network - previous.Network) * 8d / seconds : null);
    }

    internal double? PowerSince(ProcessAccounting previous, double seconds) =>
        Created > 0 && Created == previous.Created && Cycles >= previous.Cycles && seconds > 0
            ? (Cycles - previous.Cycles) / seconds / 1e6 : null;

    internal static Dictionary<int, ProcessSnapshot> Read(ref byte[]? data, Dictionary<int, ProcessSnapshot>? previous,
        Dictionary<int, ProcessSnapshot>? destination = null, ISamplerObserver? observer = null)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new PlatformNotSupportedException();
        const int Extended = 57;
        while (true)
        {
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                long start = observer == null ? 0 : Stopwatch.GetTimestamp();
                int status = NtQuerySystemInformation(Extended, data, data?.Length ?? 0, out int used);
                long read = Stopwatch.GetTimestamp();
                if (status == 0)
                {
                    var result = Parse(data.AsSpan(0, used), pin.AddrOfPinnedObject(), read, previous, destination);
                    if (observer != null)
                    {
                        var parse = Stopwatch.GetElapsedTime(read);
                        observer.ProcessQuery(Stopwatch.GetElapsedTime(start, read));
                        observer.ProcessParse(used, parse);
                    }
                    return result;
                }
                observer?.ProcessQuery(Stopwatch.GetElapsedTime(start, read));
                if (status != unchecked((int)0xc0000004) || used <= (data?.Length ?? 0))
                    throw new InvalidOperationException($"Не удалось получить список процессов Windows (0x{status:X8}).");
                data = new byte[checked(used + used / 4)];
            }
            finally { pin.Free(); }
        }
    }

    private const int Header = 256;

    private static int NextOffset(ReadOnlySpan<byte> data)
    {
        if (data.Length < Header) throw new InvalidDataException();
        int next = BitConverter.ToInt32(data);
        if (next != 0 && (next < Header || next > data.Length)) throw new InvalidDataException();
        return next;
    }

    private static int ProcessCount(ReadOnlySpan<byte> data)
    {
        int count = 1;
        while (NextOffset(data) is not 0 and var next)
        {
            count++;
            data = data[next..];
        }
        return count;
    }

    internal static Dictionary<int, ProcessSnapshot> Parse(ReadOnlySpan<byte> rest, long address, long timestamp,
        Dictionary<int, ProcessSnapshot>? previous = null, Dictionary<int, ProcessSnapshot>? destination = null)
    {
        const int ThreadSize = 136;
        if (destination != null && ReferenceEquals(destination, previous))
            throw new ArgumentException("Для нового замера нужен отдельный буфер.", nameof(destination));
        var result = destination ?? new Dictionary<int, ProcessSnapshot>(previous?.Count ?? ProcessCount(rest));
        result.Clear();
        while (true)
        {
            int next = NextOffset(rest);
            int length = next == 0 ? rest.Length : next;
            int count = BitConverter.ToInt32(rest[4..]);
            if (count < 0 || count > (length - Header) / ThreadSize)
                throw new InvalidDataException();
            var row = rest[..length];
            var extra = row[(Header + count * ThreadSize)..];
            bool suspended = count > 0;
            for (int i = 0; i < count && suspended; i++)
            {
                var thread = row[(Header + i * ThreadSize)..];
                suspended = BitConverter.ToInt32(thread[68..]) == 5 && BitConverter.ToInt32(thread[72..]) is 5 or 12;
            }

            int pid = BitConverter.ToInt32(row[80..]);
            int size = BitConverter.ToUInt16(row[56..]);
            string name;
            if (size > 0)
            {
                long offset = BitConverter.ToInt64(row[64..]) - address;
                if ((size & 1) != 0 || offset < Header || offset > length - size) throw new InvalidDataException();
                var text = MemoryMarshal.Cast<byte, char>(row.Slice((int)offset, size));
                if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) text = text[..^4];
                var old = previous?.GetValueOrDefault(pid).Name;
                name = old != null && text.SequenceEqual(old) ? old : new string(text);
            }
            else name = pid == 0 ? "Idle" : pid == 4 ? "System" : $"PID {pid}";

            long created = BitConverter.ToInt64(row[32..]);
            var counters = new ProcessCounters(created, timestamp,
                BitConverter.ToInt64(row[40..]) + BitConverter.ToInt64(row[48..]),
                Transfer(row[232..]), Transfer(row[240..]));
            var accounting = new ProcessAccounting(created,
                extra.Length >= 160 ? BitConverter.ToUInt64(extra) + BitConverter.ToUInt64(extra[8..]) : null,
                extra.Length >= 160 ? BitConverter.ToUInt64(extra[152..]) : null,
                BitConverter.ToUInt64(row[24..]), suspended);
            result.Add(pid, new(name, BitConverter.ToInt32(row[88..]), count, BitConverter.ToInt32(row[96..]),
                BitConverter.ToInt64(row[144..]), BitConverter.ToInt64(row[200..]), counters, accounting)
            { SessionId = BitConverter.ToInt32(row[100..]) });
            if (next == 0) return result;
            rest = rest[next..];
            address += next;
        }
    }

    private static ulong? Transfer(ReadOnlySpan<byte> bytes) =>
        BitConverter.ToInt64(bytes) is >= 0 and var value ? (ulong)value : null;
}

internal record struct ProcessSnapshot(string Name, int ParentPid, int Threads, int Handles,
    long WorkingSetBytes, long PrivateBytes, ProcessCounters Counters, ProcessAccounting Accounting)
{
    internal int SessionId { get; init; }
    internal double? Trend { get; set; }
    internal ProcessLiveEntry? Published { get; set; }
}
