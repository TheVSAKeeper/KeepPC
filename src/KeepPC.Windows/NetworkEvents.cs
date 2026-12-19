using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Windows;

internal struct TrafficBytes
{
    internal long Received, Sent;

    internal void Add(TrafficBytes other)
    {
        Received += other.Received;
        Sent += other.Sent;
    }

    internal readonly NetworkTraffic Rate(double seconds, NetworkRole role = NetworkRole.None) =>
        Received == 0 && Sent == 0 && role == NetworkRole.None ? NetworkTraffic.Idle :
        new(Received * 8d / seconds, Sent * 8d / seconds, role);
}

internal sealed class NetworkEvents
{
    internal static readonly Guid Provider = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    private readonly Dictionary<(int Pid, LocalEndpoint Peer), TrafficBytes> _local = [];
    internal Dictionary<int, TrafficBytes> External { get; } = [];
    internal bool HasLocalTraffic => _local.Count != 0;
    internal bool HasUdp { get; private set; }
    internal bool Complete { get; private set; } = true;

    internal void Clear()
    {
        External.Clear();
        _local.Clear();
        HasUdp = false;
        Complete = true;
    }

    internal void Read(ushort id, byte version, ReadOnlySpan<byte> payload)
    {
        if (id is not (10 or 11 or 26 or 27 or 42 or 43 or 58 or 59)) return;
        bool ipv6 = (id & 16) != 0;
        bool udp = id >= 42;
        bool receive = (id & 1) != 0;
        int length = ipv6 ? 16 : 4;
        int ports = 8 + length * 2;
        if (version != 0 || payload.Length < ports + 4)
        {
            Complete = false;
            return;
        }
        int pid = BitConverter.ToInt32(payload);
        uint size = BitConverter.ToUInt32(payload[4..]);
        if (size == 0) return;
        var destination = LocalEndpoint.Read(payload.Slice(8, length), payload[ports..], udp);
        var source = LocalEndpoint.Read(payload.Slice(8 + length, length), payload[(ports + 2)..], udp);
        bool loopback = destination.IsLoopback || source.IsLoopback;
        if (loopback) HasUdp |= udp;
        ref var bytes = ref (loopback
            ? ref CollectionsMarshal.GetValueRefOrAddDefault(_local, (pid, udp && receive ? source : destination), out _)
            : ref CollectionsMarshal.GetValueRefOrAddDefault(External, pid, out _));
        if (receive) bytes.Received += size;
        else bytes.Sent += size;
    }

    internal void IncludeClients(LoopbackListeners listeners, HashSet<int> relays)
    {
        foreach (var (key, bytes) in _local)
        {
            int owner = listeners.Owner(key.Peer);
            if (owner == 0 || owner == key.Pid || !relays.Contains(owner)) continue;
            ref var client = ref CollectionsMarshal.GetValueRefOrAddDefault(External, key.Pid, out _);
            client.Add(bytes);
        }
    }
}
