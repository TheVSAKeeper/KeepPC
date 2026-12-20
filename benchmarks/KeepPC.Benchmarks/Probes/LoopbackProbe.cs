using System.Net;
using System.Net.Sockets;
using KeepPC.Core;
using KeepPC.Windows;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class LoopbackProbe
{
    private const int TcpRequest = 4100, TcpResponse = 6300, UdpRequest = 510, UdpResponse = 850;

    private static IPAddress Address(string mode) => mode == "ipv4" ? IPAddress.Loopback : IPAddress.IPv6Loopback;

    internal static async Task RunAsync(ProbeRun run)
    {
        string? original = Environment.GetEnvironmentVariable("ALL_PROXY");
        try
        {
            if (!RealtimeTrace.Elevated) run.Unavailable("Без прав администратора проверяется только отсутствие измеренных скоростей.");
            if (Socket.OSSupportsIPv4) await MeasureAsync(run, "ipv4");
            else run.Unavailable("IPv4 отключён в Windows.");
            if (Socket.OSSupportsIPv6) await MeasureAsync(run, "ipv6");
            else run.Unavailable("IPv6 отключён в Windows.");
        }
        finally { Environment.SetEnvironmentVariable("ALL_PROXY", original); }
    }

    private static async Task MeasureAsync(ProbeRun run, string mode)
    {
        await using var worker = new ProbeWorker(mode);
        var ip = Address(mode);
        var tcpEndpoint = new IPEndPoint(ip, int.Parse(await worker.ReadAsync()));
        var udpEndpoint = new IPEndPoint(ip, int.Parse(await worker.ReadAsync()));
        // Check the transport before starting ETW. Windows can expose ::1 and still deny local traffic.
        using var tcp = new TcpClient(ip.AddressFamily);
        try { await tcp.ConnectAsync(tcpEndpoint); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AccessDenied)
        {
            run.Unavailable($"Windows запретила локальное соединение TCP ({mode}).");
        }
        using var udp = new UdpClient(ip.AddressFamily);
        bool datagrams = false;
        try
        {
            udp.Connect(udpEndpoint);
            datagrams = await ExchangeUdpAsync();
            if (!datagrams) run.Unavailable($"До запуска сборщика не пришёл локальный ответ UDP ({mode}) за интервал замера.");
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AccessDenied)
        {
            run.Unavailable($"Windows запретила локальную передачу UDP ({mode}).");
        }
        if (!tcp.Connected && !datagrams) return;
        Environment.SetEnvironmentVariable("ALL_PROXY", $"socks5://{tcpEndpoint}");
        using var samples = ProbeMonitor.Observe(MonitorFixture.Period, CancellationToken.None).GetEnumerator();
        Require(samples.MoveNext(), "Нет начального замера сети.");
        if (tcp.Connected)
        {
            var stream = tcp.GetStream();
            await stream.WriteAsync(new byte[TcpRequest]);
            await stream.ReadExactlyAsync(new byte[TcpResponse]);
            Check("tcp", TcpRequest, TcpResponse);
        }
        if (datagrams)
        {
            Require(await ExchangeUdpAsync(), "Во время замера не пришёл ответ UDP.");
            Check("udp", UdpRequest, UdpResponse);
        }

        async Task<bool> ExchangeUdpAsync()
        {
            await udp.SendAsync(new byte[UdpRequest]);
            if (!udp.Client.Poll(MonitorFixture.Period, SelectMode.SelectRead)) return false;
            var response = await udp.ReceiveAsync();
            Require(response.Buffer.Length == UdpResponse, "Неполный ответ UDP.");
            return true;
        }

        void Check(string protocol, int sent, int received)
        {
            Require(samples.MoveNext(), "Нет замера после передачи.");
            var sample = samples.Current;
            var client = sample.Processes.Single(p => p.Pid == Environment.ProcessId).Traffic;
            var relay = sample.Processes.Single(p => p.Pid == worker.Pid).Traffic;
            var source = sample.Devices.Traffic!.Source;
            double? Bytes(double? rate) => rate.HasValue ? Math.Round(rate.Value * sample.Elapsed.TotalSeconds / 8) : null;
            var rx = Bytes(client?.ReceiveBitsPerSec);
            var tx = Bytes(client?.SendBitsPerSec);
            var duplicate = Bytes(relay?.TotalBitsPerSec);
            run.Record(mode + "-" + protocol, new { Source = source.ToString(), Received = rx, Sent = tx, Duplicate = duplicate });
            Require(relay?.IsRelay == true, "Не распознан владелец локального порта.");
            if (!RealtimeTrace.Elevated)
            {
                Require(source == NetworkSource.AdministratorRequired && rx == null && tx == null,
                    "Отсутствующие показания представлены как измеренные.");
                return;
            }
            Require(source == NetworkSource.Events && received == rx && sent == tx && duplicate == 0,
                $"Неверное распределение трафика {mode} {protocol}.");
        }
    }

    internal static async Task ServeAsync(string mode)
    {
        var ip = Address(mode);
        using var listener = new TcpListener(ip, 0);
        listener.Start();
        using var udp = new UdpClient(new IPEndPoint(ip, 0));
        Console.WriteLine(((IPEndPoint)listener.LocalEndpoint).Port);
        Console.WriteLine(((IPEndPoint)udp.Client.LocalEndPoint!).Port);

        using var stop = new CancellationTokenSource();
        var closed = Task.Run(Console.ReadLine);
        var exchange = Task.WhenAll(TcpAsync(stop.Token), UdpAsync(stop.Token));
        if (await Task.WhenAny(closed, exchange) == closed) await stop.CancelAsync();
        try { await exchange; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await closed;

        async Task TcpAsync(CancellationToken token)
        {
            using var accepted = await listener.AcceptTcpClientAsync(token);
            var stream = accepted.GetStream();
            await stream.ReadExactlyAsync(new byte[TcpRequest], token);
            await stream.WriteAsync(new byte[TcpResponse], token);
        }

        async Task UdpAsync(CancellationToken token)
        {
            for (int i = 0; i < 2; i++)
            {
                var request = await udp.ReceiveAsync(token);
                Require(request.Buffer.Length == UdpRequest, "Неполный запрос UDP.");
                await udp.SendAsync(new byte[UdpResponse], request.RemoteEndPoint, token);
            }
        }
    }
}
