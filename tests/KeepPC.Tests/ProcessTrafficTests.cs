using System.Diagnostics;
using KeepPC.Core;
using KeepPC.Windows;
using Microsoft.Win32;

namespace KeepPC.Tests;

public sealed class ProcessTrafficTests
{
    [Test]
    public async Task OnlyTheOwnerRestartsItsInterruptedNetworkSession()
    {
        string kind = $"NetworkTest-{Guid.NewGuid():N}";
        using var owner = new NetworkCapture(kind);
        owner.Begin();
        if (!RealtimeTrace.Elevated)
        {
            await Assert.That(owner.Cut(CancellationToken.None).Source).IsEqualTo(NetworkSource.AdministratorRequired);
            return;
        }
        await Assert.That(owner.Cut(CancellationToken.None).Source).IsEqualTo(NetworkSource.Events);
        using var other = new NetworkCapture(kind);
        other.Begin();
        await Assert.That(other.Cut(CancellationToken.None).Source).IsEqualTo(NetworkSource.TraceUnavailable);
        using var stop = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "logman.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            ArgumentList = { "stop", RealtimeTrace.Name(kind), "-ets" }
        })!;
        await stop.WaitForExitAsync();
        await Assert.That(stop.ExitCode).IsEqualTo(0);
        await Assert.That(owner.Cut(CancellationToken.None).Source).IsEqualTo(NetworkSource.EventsLost);
        await Assert.That(owner.Cut(CancellationToken.None).Source).IsEqualTo(NetworkSource.Events);
    }

    private static ProcessSnapshot Snapshot(long created) =>
        new("Test", 0, 0, 0, 0, 0, new(created, 0, 0, null, null), default);

    [Test]
    public async Task UnknownExitedAndReusedPidsStayUnattributed()
    {
        var traffic = new ProcessTraffic();
        var events = new NetworkEvents();
        var now = Snapshot(20);
        Dictionary<int, ProcessSnapshot> previous = new() { [51] = now, [52] = Snapshot(8), [53] = now };
        Dictionary<int, ProcessSnapshot> current = new() { [51] = now, [52] = now, [54] = now, [55] = now };
        foreach (int pid in new[] { -1, 51, 52, 53, 54 })
            events.Read(11, 0, NetworkEventTests.Packet(pid, 100, "192.0.2.1", "198.51.100.1"));
        var result = traffic.Update(NetworkSource.Events, events, 2, previous, current, [new(51, 25), new(52, 9)]);
        await Assert.That(traffic.Read(51, now, now)).IsEqualTo(new NetworkTraffic(400, 0, NetworkRole.AutomaticRelay));
        await Assert.That(traffic.Read(52, previous[52], now)).IsNull();
        await Assert.That(traffic.Read(54, null, now)).IsNull();
        await Assert.That(result.Unattributed).IsEqualTo(new NetworkTraffic(1600, 0));
        await Assert.That(result.Limitation).IsNull();
    }

    [Test]
    [Arguments(NetworkSource.AdministratorRequired)]
    [Arguments(NetworkSource.TraceUnavailable)]
    [Arguments(NetworkSource.EventsLost)]
    public async Task FallbackKeepsRoleWithoutInventingDirections(NetworkSource source)
    {
        var traffic = new ProcessTraffic();
        var now = Snapshot(4);
        var events = new NetworkEvents();
        events.Read(10, 0, NetworkEventTests.Packet(12, 100, "192.0.2.1", "198.51.100.1"));
        var result = traffic.Update(source, events, 1, new() { [12] = now }, new() { [12] = now }, [new(12, 6)]);
        await Assert.That(result.Unattributed).IsNull();
        await Assert.That(result.Limitation).IsNotNull();
        await Assert.That(traffic.Read(12, now, now)).IsEqualTo(new NetworkTraffic(null, null, NetworkRole.AutomaticRelay));
    }

    [Test]
    public async Task RuleUsesAnExistingImageAndSurvivesOnlyForItsVerifiedLifetime()
    {
        string key = $@"Software\KeepPC-tests-{Guid.NewGuid():N}";
        using var process = Process.GetCurrentProcess();
        var start = new DateTimeOffset(process.StartTime.ToUniversalTime());
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath!);
        var writer = new NetworkRules(key);
        try
        {
            await Assert.That(() => writer.Save(process.Id, DateTimeOffset.MinValue, NetworkRole.ManualRelay)).Throws<InvalidOperationException>();
            await Assert.That(() => writer.Save(process.Id, start.AddTicks(-1), NetworkRole.ManualRelay)).Throws<InvalidOperationException>();
            foreach (var role in new[] { NetworkRole.ManualRelay, NetworkRole.ManualApplication, NetworkRole.None })
            {
                writer.Save(process.Id, start, role);
                var reader = new NetworkRules(key);
                reader.Refresh(new Dictionary<int, ProcessSnapshot> { [process.Id] = Snapshot(start.ToFileTime()) });
                await Assert.That(reader.Get(process.Id, name, start.ToFileTime())).IsEqualTo(role);
                await Assert.That(reader.Get(process.Id, name, start.AddTicks(1).ToFileTime())).IsEqualTo(NetworkRole.None);
            }
        }
        finally { Registry.CurrentUser.DeleteSubKey(key, false); }
    }
}
