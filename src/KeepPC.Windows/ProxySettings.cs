using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;

namespace KeepPC.Windows;

internal static class ProxySettings
{
    [StructLayout(LayoutKind.Sequential)]
    private struct UserProxy
    {
        public int AutoDetect;
        public nint Script, Proxy, Bypass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DefaultProxy
    {
        public uint AccessType;
        public nint Proxy, Bypass;
    }

    [DllImport("winhttp.dll", ExactSpelling = true)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out UserProxy user);

    [DllImport("winhttp.dll", ExactSpelling = true)]
    private static extern bool WinHttpGetDefaultProxyConfiguration(out DefaultProxy machine);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalFree(nint memory);

    internal static void Read(HashSet<LocalEndpoint> endpoints)
    {
        if (WinHttpGetIEProxyConfigForCurrentUser(out var user))
        {
            try { Add(Marshal.PtrToStringUni(user.Proxy), endpoints); }
            finally
            {
                GlobalFree(user.Script);
                GlobalFree(user.Proxy);
                GlobalFree(user.Bypass);
            }
        }
        if (WinHttpGetDefaultProxyConfiguration(out var machine))
        {
            const uint NamedProxy = 3;
            try
            {
                if (machine.AccessType == NamedProxy) Add(Marshal.PtrToStringUni(machine.Proxy), endpoints);
            }
            finally
            {
                GlobalFree(machine.Proxy);
                GlobalFree(machine.Bypass);
            }
        }
    }

    internal static void Add(string? setting, HashSet<LocalEndpoint> result)
    {
        if (string.IsNullOrWhiteSpace(setting)) return;
        foreach (string part in setting.Split([';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = part.IndexOf('=');
            int scheme = part.IndexOf("://", StringComparison.Ordinal);
            string value = equals >= 0 && (scheme < 0 || equals < scheme) ? part[(equals + 1)..] : part;
            if (!Uri.TryCreate(value.Contains("://") ? value : "http://" + value, UriKind.Absolute, out var uri)
                || uri.Port is <= 0 or > ushort.MaxValue) continue;
            ushort port = (ushort)uri.Port;
            if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new(0x7f000001, port, false));
                result.Add(new(LocalEndpoint.V6Loopback, port, false));
            }
            else if (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip))
            {
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                uint address = ip.Equals(IPAddress.IPv6Loopback) ? LocalEndpoint.V6Loopback :
                    BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
                result.Add(new(address, port, false));
            }
        }
    }
}
