using System.Runtime.InteropServices;

namespace KeepPC.Windows;

public readonly record struct ProcessAccounting(long Created, ulong Disk, ulong Network, ulong Cycles, bool Suspended)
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

    public static Dictionary<int, ProcessAccounting> Read()
    {
        byte[]? buffer = null;
        return Read(ref buffer);
    }

    internal static Dictionary<int, ProcessAccounting> Read(ref byte[]? data)
    {
        Dictionary<int, ProcessAccounting> result = [];
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return result;
        const int Extended = 57, Header = 256, ThreadSize = 136;
        int used;
        while (true)
        {
            int status = NtQuerySystemInformation(Extended, data, data?.Length ?? 0, out used);
            if (status == 0) break;
            if (status != unchecked((int)0xc0000004) || used <= (data?.Length ?? 0)) return result;
            data = new byte[used + used / 4];
        }
        var rest = data.AsSpan(0, used);
        while (rest.Length >= Header)
        {
            int next = BitConverter.ToInt32(rest);
            int length = next == 0 ? rest.Length : next;
            int count = BitConverter.ToInt32(rest[4..]);
            if (length < Header || length > rest.Length || count < 0 || count > (length - Header) / ThreadSize) break;
            var extra = rest.Slice(Header + count * ThreadSize, length - Header - count * ThreadSize);
            if (extra.Length >= 160)
            {
                bool suspended = count > 0;
                for (int i = 0; i < count && suspended; i++)
                {
                    var thread = rest[(Header + i * ThreadSize)..];
                    suspended = BitConverter.ToInt32(thread[68..]) == 5 && BitConverter.ToInt32(thread[72..]) is 5 or 12;
                }
                result[BitConverter.ToInt32(rest[80..])] = new(BitConverter.ToInt64(rest[32..]),
                    BitConverter.ToUInt64(extra) + BitConverter.ToUInt64(extra[8..]),
                    BitConverter.ToUInt64(extra[152..]), BitConverter.ToUInt64(rest[24..]), suspended);
            }
            if (next == 0) break;
            rest = rest[next..];
        }
        return result;
    }
}
