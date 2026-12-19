using System.Buffers.Binary;
using System.Net;
using KeepPC.Core;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class NetworkEventTests
{
    internal static byte[] Packet(int pid, int size, string source, string destination, ushort local = 50000, ushort peer = 9000)
    {
        var src = IPAddress.Parse(source).GetAddressBytes();
        var dest = IPAddress.Parse(destination).GetAddressBytes();
        var payload = new byte[12 + 2 * dest.Length];
        BitConverter.TryWriteBytes(payload, pid);
        BitConverter.TryWriteBytes(payload.AsSpan(4), size);
        dest.CopyTo(payload, 8);
        src.CopyTo(payload, 8 + dest.Length);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(^4), peer);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(^2), local);
        return payload;
    }

    [Test]
    [Arguments(10, "192.0.2.1", "198.51.100.1")]
    [Arguments(26, "2001:db8::1", "2001:db8::2")]
    [Arguments(42, "192.0.2.1", "198.51.100.1")]
    [Arguments(58, "2001:db8::1", "2001:db8::2")]
    public async Task ProviderPayloadSuppliesProcessAndDirectionalBytes(int send, string source, string destination)
    {
        var events = new NetworkEvents();
        events.Read((ushort)send, 0, Packet(57, 48, source, destination));
        events.Read((ushort)(send + 1), 0, Packet(57, 120, source, destination));
        events.Read(14, 0, Packet(57, 48, source, destination));
        await Assert.That(events.External[57].Rate(2)).IsEqualTo(new NetworkTraffic(480, 192));
        await Assert.That(events.Complete).IsTrue();
        events.Clear();
        await Assert.That(events.External.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments(10, "127.0.0.1")]
    [Arguments(26, "::1")]
    [Arguments(42, "127.0.0.1")]
    [Arguments(58, "::1")]
    public async Task OnlyTheClientSideOfAProxySocketCounts(int send, string host)
    {
        bool v6 = host == "::1", udp = send >= 42;
        var listeners = new LoopbackListeners();
        var data = new byte[4 + (v6 ? udp ? 28 : 56 : udp ? 12 : 24)];
        data[0] = 1;
        int offset = v6 || udp ? 4 : 8;
        IPAddress.Parse(host).GetAddressBytes().CopyTo(data, offset);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + (v6 ? 20 : 4)), 9000);
        BitConverter.TryWriteBytes(data.AsSpan(^4), 35);
        listeners.Parse(data, v6, udp);

        var events = new NetworkEvents();
        events.Read((ushort)send, 0, Packet(15, 41, host, host));
        events.Read((ushort)(send + 1), 0, udp ? Packet(15, 120, host, host, 9000, 50000) : Packet(15, 120, host, host));
        events.Read((ushort)send, 0, Packet(35, 120, host, host, 9000, 50000));
        events.Read((ushort)(send + 1), 0, udp ? Packet(35, 41, host, host) : Packet(35, 41, host, host, 9000, 50000));
        events.Read((ushort)send, 0, Packet(15, 500, host, host, 50100, 8000));
        await Assert.That(events.HasUdp).IsEqualTo(udp);
        events.IncludeClients(listeners, []);
        await Assert.That(events.External.Count).IsEqualTo(0);
        events.IncludeClients(listeners, [35]);
        await Assert.That(events.External.Keys.Single()).IsEqualTo(15);
        await Assert.That(events.External[15].Rate(1)).IsEqualTo(new NetworkTraffic(960, 328));
    }

    [Test]
    [Arguments(false, "127.0.0.1", "192.0.2.1")]
    [Arguments(true, "::1", "2001:db8::1")]
    public async Task WildcardListenerRequiresAnUnambiguousLocalPeer(bool ipv6, string loopback, string remote)
    {
        var listeners = new LoopbackListeners();
        var data = new byte[ipv6 ? 60 : 28];
        data[0] = 1;
        var port = data.AsSpan(ipv6 ? 24 : 12, 2);
        BinaryPrimitives.WriteUInt16BigEndian(port, 7000);
        data[^4] = 90;
        listeners.Parse(data, ipv6, false);
        var local = LocalEndpoint.Read(IPAddress.Parse(loopback).GetAddressBytes(), port, false);
        var foreign = LocalEndpoint.Read(IPAddress.Parse(remote).GetAddressBytes(), port, false);
        await Assert.That(listeners.Owner(local)).IsEqualTo(90);
        await Assert.That(listeners.Owner(foreign)).IsEqualTo(0);
        IPAddress.Parse(loopback).GetAddressBytes().CopyTo(data, ipv6 ? 4 : 8);
        listeners.Parse(data, ipv6, false);
        await Assert.That(listeners.Owner(local)).IsEqualTo(90);
        data[^4] = 91;
        var reverse = new LoopbackListeners();
        reverse.Parse(data, ipv6, false);
        data.AsSpan(ipv6 ? 4 : 8, ipv6 ? 16 : 4).Clear();
        data[^4] = 90;
        reverse.Parse(data, ipv6, false);
        await Assert.That(reverse.Owner(local)).IsEqualTo(0);
    }

    [Test]
    public async Task AmbiguousListenerCannotIdentifyAnOwner()
    {
        var listeners = new LoopbackListeners();
        var data = new byte[28];
        data[0] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 7000);
        data[24] = 99;
        listeners.Parse(data, false, false);
        var endpoint = new LocalEndpoint(0x7f000001, 7000, false);
        await Assert.That(listeners.Owner(endpoint)).IsEqualTo(99);
        data[24] = 82;
        listeners.Parse(data, false, false);
        await Assert.That(listeners.Owner(endpoint)).IsEqualTo(0);
    }

    [Test]
    [Arguments(10, 0, 19)]
    [Arguments(27, 0, 43)]
    [Arguments(43, 1, 60)]
    public async Task UnknownLayoutInvalidatesOnlyThisInterval(int id, int version, int size)
    {
        var events = new NetworkEvents();
        events.Read((ushort)id, (byte)version, new byte[size]);
        await Assert.That(events.Complete).IsFalse();
        events.Clear();
        await Assert.That(events.Complete).IsTrue();
    }

    [Test]
    [Arguments("http=127.0.0.1:8080;https=127.0.0.1:8080;socks=127.0.0.1:1080", 2)]
    [Arguments("socks5://[::1]:9050", 1)]
    [Arguments("http://localhost:3128", 2)]
    [Arguments("http=http://127.0.0.1:8080;https=socks5://[::1]:9050", 2)]
    [Arguments("http://user=example@localhost:3128", 2)]
    [Arguments("socks=192.0.2.1:8080;https=notlocalhost:8443", 0)]
    [Arguments("http=127.0.0.1:70000", 0)]
    public async Task OnlyLoopbackProxySettingsAreUsed(string value, int expected)
    {
        HashSet<LocalEndpoint> ports = [];
        ProxySettings.Add(value, ports);
        await Assert.That(ports.Count).IsEqualTo(expected);
    }
}
