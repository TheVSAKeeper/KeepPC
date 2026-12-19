using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace KeepPC.Windows;

internal readonly record struct TunnelOwner(int Pid, long Arrival)
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Property(Guid format, uint id)
    {
        public readonly Guid Format = format;
        public readonly uint Id = id;
    }

    private static readonly Property Creator = new(new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 25);
    private static readonly Property LastArrival = new(new("83da6326-97a6-4088-9453-a1923f573b29"), 102);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in Property key, out uint type, ref long value,
        ref uint size, uint flags);

    private static long Read(uint node, in Property key, uint expectedType, uint length)
    {
        long value = 0;
        uint size = length;
        return CM_Get_DevNode_PropertyW(node, in key, out uint type, ref value, ref size, 0) == 0 &&
            type == expectedType && size == length ? value : 0;
    }

    internal static TunnelOwner Find(Guid adapter)
    {
        try
        {
            const string Network = @"SYSTEM\CurrentControlSet\Control\Network\{4d36e972-e325-11ce-bfc1-08002be10318}";
            using var connection = Registry.LocalMachine.OpenSubKey($@"{Network}\{adapter:B}\Connection");
            if (connection?.GetValue("PnpInstanceID") is not string instance || CM_Locate_DevNodeW(out uint node, instance, 0) != 0)
                return default;
            return new((int)Read(node, in Creator, 7, 4), Read(node, in LastArrival, 16, 8));
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException) { return default; }
    }

    internal bool Matches(long created) => Pid > 4 && created > 0 && created <= Arrival;
}
