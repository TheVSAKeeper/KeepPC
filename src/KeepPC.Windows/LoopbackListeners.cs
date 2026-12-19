using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace KeepPC.Windows;

internal readonly record struct LocalEndpoint(uint Address, ushort Port, bool Udp)
{
    internal const uint V6Loopback = 1;
    internal const uint V6Any = uint.MaxValue;
    internal bool IsLoopback => Address == V6Loopback || Address >> 24 == 127;

    internal static LocalEndpoint Read(ReadOnlySpan<byte> ip, ReadOnlySpan<byte> port, bool udp)
    {
        uint address = 2;
        if (ip.Length == 4)
        {
            uint ipv4 = BinaryPrimitives.ReadUInt32BigEndian(ip);
            if (ipv4 == 0 || ipv4 >> 24 == 127) address = ipv4;
        }
        else if (ip.Length == 16 && BinaryPrimitives.ReadUInt64BigEndian(ip) == 0)
        {
            uint prefix = BinaryPrimitives.ReadUInt32BigEndian(ip[8..]);
            uint suffix = BinaryPrimitives.ReadUInt32BigEndian(ip[12..]);
            if (prefix == 0 && suffix is 0 or 1) address = suffix == 0 ? V6Any : V6Loopback;
            else if (prefix == 0xffff && suffix >> 24 == 127) address = suffix;
        }
        return new(address, BinaryPrimitives.ReadUInt16BigEndian(port), udp);
    }
}

internal sealed class LoopbackListeners
{
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable([Out] byte[]? data, ref int length, bool order,
        uint family, int tableClass, int reserved);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedUdpTable([Out] byte[]? data, ref int length, bool order,
        uint family, int tableClass, int reserved);

    private byte[]? _buffer;
    private readonly Dictionary<LocalEndpoint, int> _owners = [];
    private readonly HashSet<LocalEndpoint> _proxies = [];
    private readonly HashSet<LocalEndpoint> _environment = [];

    internal LoopbackListeners()
    {
        foreach (var variable in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" })
            ProxySettings.Add(Environment.GetEnvironmentVariable(variable), _environment);
    }

    internal void Refresh(bool hasLocalTraffic, bool hasUdp, HashSet<int> relays)
    {
        _owners.Clear();
        _proxies.Clear();
        _proxies.UnionWith(_environment);
        ProxySettings.Read(_proxies);
        if (_proxies.Count == 0 && (!hasLocalTraffic || relays.Count == 0)) return;
        ReadTable(false, false);
        ReadTable(true, false);
        if (hasUdp)
        {
            ReadTable(false, true);
            ReadTable(true, true);
        }
        foreach (var endpoint in _proxies)
            if (Owner(endpoint) is > 4 and var pid) relays.Add(pid);
    }

    internal int Owner(LocalEndpoint endpoint)
    {
        if (!endpoint.IsLoopback) return 0;
        bool exact = _owners.TryGetValue(endpoint, out int pid);
        uint any = endpoint.Address == LocalEndpoint.V6Loopback ? LocalEndpoint.V6Any : 0;
        if (!_owners.TryGetValue(endpoint with { Address = any }, out int wildcard)) return pid;
        return !exact || pid == wildcard ? wildcard : 0;
    }

    private void ReadTable(bool ipv6, bool udp)
    {
        uint family = ipv6 ? 23u : 2u;
        while (true)
        {
            int length = _buffer?.Length ?? 0;
            uint result = udp ? GetExtendedUdpTable(_buffer, ref length, false, family, 1, 0)
                : GetExtendedTcpTable(_buffer, ref length, false, family, 3, 0);
            if (result == 0)
            {
                Parse(_buffer.AsSpan(0, length), ipv6, udp);
                return;
            }
            if (result != 122 || length <= (_buffer?.Length ?? 0)) return;
            _buffer = new byte[checked(length + length / 4)];
        }
    }

    internal void Parse(ReadOnlySpan<byte> data, bool ipv6, bool udp)
    {
        if (data.Length < 4) return;
        int count = BitConverter.ToInt32(data);
        int size = ipv6 ? udp ? 28 : 56 : udp ? 12 : 24;
        if (count < 0 || count > (data.Length - 4) / size) return;
        int offset = ipv6 || udp ? 0 : 4;
        for (int i = 0; i < count; i++)
        {
            var row = data.Slice(4 + i * size, size);
            var endpoint = LocalEndpoint.Read(row.Slice(offset, ipv6 ? 16 : 4), row[(ipv6 ? 20 : offset + 4)..], udp);
            if (!endpoint.IsLoopback && endpoint.Address is not (0 or LocalEndpoint.V6Any)) continue;
            int pid = BitConverter.ToInt32(row[^4..]);
            if (!_owners.TryAdd(endpoint, pid) && _owners[endpoint] != pid) _owners[endpoint] = 0;
        }
    }
}
