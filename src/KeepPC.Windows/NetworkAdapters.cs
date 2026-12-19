using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Windows;

internal sealed class NetworkAdapters : IDisposable
{
    [InlineArray(257)]
    internal struct InterfaceName
    {
        private char _first;
    }

    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    internal struct InterfaceRow
    {
        [FieldOffset(0)] internal ulong Luid;
        [FieldOffset(8)] internal uint Index;
        [FieldOffset(12)] internal Guid Id;
        [FieldOffset(28)] internal InterfaceName Alias;
        [FieldOffset(1128)] internal uint Type;
        [FieldOffset(1152)] internal byte Flags;
        [FieldOffset(1156)] internal OperationalStatus Status;
        [FieldOffset(1200)] internal long Speed;
        [FieldOffset(1208)] internal ulong Received;
        [FieldOffset(1280)] internal ulong Sent;

        internal readonly bool Hardware => (Flags & 1) != 0 && Type is not (23 or 24 or 53 or 131);
        internal readonly bool Filter => (Flags & 2) != 0 || Type == 24;
        internal readonly bool? Connected => Status switch
        {
            OperationalStatus.Up => true,
            OperationalStatus.Down or OperationalStatus.Testing or OperationalStatus.Dormant
                or OperationalStatus.NotPresent or OperationalStatus.LowerLayerDown => false,
            _ => null
        };

        internal readonly string AdapterName()
        {
            ReadOnlySpan<char> name = Alias;
            int end = name.IndexOf('\0');
            return end > 0 ? new string(name[..end]) : $"Сетевой адаптер {Index}";
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetIfTable2(out nint table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(nint table);

    private sealed record Link(string Name, string Alias, string Type, string? Address, bool HasAddress, TunnelOwner Owner);
    private readonly List<TunnelOwner> _owners = [];
    internal IReadOnlyList<TunnelOwner> Owners => _owners;
    private Dictionary<Guid, Link> _links = [];
    private Dictionary<Guid, Counts> _previous = [];
    private Dictionary<Guid, Counts> _current = [];
    private readonly List<NetworkActivity> _readings = [];
    private long _timestamp;
    private int _changed = 1;

    internal readonly record struct Counts(ulong Luid, ulong Received, ulong Sent)
    {
        internal NetworkTotals Since(Counts previous, double seconds)
        {
            if (Luid == 0 || Luid != previous.Luid || seconds <= 0) return default;
            return new(Received >= previous.Received ? (Received - previous.Received) * 8d / seconds : null,
                Sent >= previous.Sent ? (Sent - previous.Sent) * 8d / seconds : null);
        }
    }

    internal NetworkAdapters() => NetworkChange.NetworkAddressChanged += OnChange;

    public void Dispose() => NetworkChange.NetworkAddressChanged -= OnChange;

    private void OnChange(object? sender, EventArgs args) => Interlocked.Exchange(ref _changed, 1);

    private void Refresh()
    {
        if (Interlocked.Exchange(ref _changed, 0) == 0) return;
        try
        {
            var links = new Dictionary<Guid, Link>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!Guid.TryParse(adapter.Id, out var id) || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                string? address = null;
                bool hasAddress = false;
                try
                {
                    var unicast = adapter.GetIPProperties().UnicastAddresses;
                    hasAddress = unicast.Count != 0;
                    foreach (var item in unicast)
                    {
                        if (item.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        address = item.Address.ToString();
                        break;
                    }
                }
                catch (NetworkInformationException) { }
                string name = adapter.Description.Replace('(', '[').Replace(')', ']').Replace('/', '_').Replace('\\', '_').Replace('#', '_');
                if (!names.Add(name)) name = names.Add(adapter.Name) ? adapter.Name : $"{name} ({adapter.Name})";
                var type = (int)adapter.NetworkInterfaceType == 53 ? "Виртуальный" : adapter.NetworkInterfaceType.ToString();
                var owner = (int)adapter.NetworkInterfaceType is 23 or 53 or 131 ? TunnelOwner.Find(id) : default;
                links[id] = new(name, adapter.Name, type, address, hasAddress, owner);
            }
            _links = links;
        }
        catch (NetworkInformationException) { Interlocked.Exchange(ref _changed, 1); }
    }

    internal unsafe IReadOnlyList<NetworkActivity> Read(IReadOnlyList<NetworkActivity> fallback)
    {
        Refresh();
        _owners.Clear();
        if (GetIfTable2(out nint table) != 0)
        {
            _previous.Clear();
            return fallback;
        }
        try
        {
            var rows = new ReadOnlySpan<InterfaceRow>((void*)(table + 8), Marshal.ReadInt32(table));
            return ReadRows(rows, Stopwatch.GetTimestamp(), fallback);
        }
        finally { FreeMibTable(table); }
    }

    internal IReadOnlyList<NetworkActivity> ReadRows(ReadOnlySpan<InterfaceRow> rows, long now, IReadOnlyList<NetworkActivity> fallback)
    {
        double seconds = Stopwatch.GetElapsedTime(_timestamp, now).TotalSeconds;
        _timestamp = now;
        _readings.Clear();
        _current.Clear();
        foreach (ref readonly var row in rows)
        {
            if (row.Filter) continue;
            bool? connected = row.Connected;
            if (!_links.TryGetValue(row.Id, out var link))
            {
                if (!row.Hardware) continue;
                string name = row.AdapterName();
                _links[row.Id] = link = new(name, name, ((NetworkInterfaceType)row.Type).ToString(), null, false, default);
            }
            if (!row.Hardware && (connected == false || !link.HasAddress)) continue;
            if (!row.Hardware && connected == true && link.Owner.Pid > 4) _owners.Add(link.Owner);
            var counts = new Counts(row.Luid, row.Received, row.Sent);
            if (connected == true) _current[row.Id] = counts;
            var rate = connected == true ? counts.Since(_previous.GetValueOrDefault(row.Id), seconds) : default;
            _readings.Add(new(row.Hardware ? link.Name : link.Alias, rate.ReceiveBps, rate.SendBps, connected,
                row.Speed > 0 ? row.Speed : null, link.Type, link.Address)
            { External = row.Hardware });
        }
        (_previous, _current) = (_current, _previous);
        if (_readings.Count == 0) return fallback;
        _readings.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _readings.ToArray();
    }
}
