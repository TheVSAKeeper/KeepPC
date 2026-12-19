using System.Text.Json;
using KeepPC.Cli;
using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class NetworkHistoryTests
{
    private static ProcessLiveEntry Entry(int pid, NetworkTraffic? traffic) =>
        new(pid, 0, "test", "", true, 0, 10, 20, 2, 1, 0, 0, 0, 0)
        { StartedAtUtc = DateTimeOffset.UnixEpoch, Traffic = traffic };

    private static LiveSample Sample() => new(DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(1),
        new(1, null, null, 8), new(32, 12, 20, 40, 12, null, null), [],
        [Entry(10, new(80, 20)), Entry(11, new(50, 0)), Entry(12, new(200, 30, NetworkRole.ManualRelay)),
            Entry(13, NetworkTraffic.Idle), Entry(14, null)], null, null)
    {
        Devices = new([new("Ethernet", 210, 40, true) { External = true }, new("TUN", 130, 20, true) { External = false }], [])
        { Traffic = new(NetworkSource.Events, new(15, 5)) }
    };

    [Test]
    public async Task AllActiveApplicationsRemainAvailableBeyondRankingAndAcrossPipe()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5), TimeProvider.System);
        history.Append(Sample());
        history.Append(Sample() with { Processes = [Entry(11, NetworkTraffic.Idle)] });
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        using var stop = new CancellationTokenSource();
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            var report = await host.ReadAsync(new(0, 1, 0), stop.Token);
            var point = report.Samples[0];
            await Assert.That(point.TopNetwork.Single().Pid).IsEqualTo(10);
            await Assert.That(point.NetworkProcesses.Select(p => p.Pid).SequenceEqual([12, 10, 11])).IsTrue();
            await Assert.That(point.NetworkProcesses[0].Traffic?.IsRelay).IsTrue();
            await Assert.That(point.NetworkProcesses[2].Traffic?.SendBitsPerSec).IsEqualTo(0d);
            await Assert.That(point.Devices.Traffic?.Unattributed).IsEqualTo(new NetworkTraffic(15, 5));
            await Assert.That(point.Devices.ExternalNetwork.TotalBps).IsEqualTo(250d);
            var pid = await host.ReadAsync(new(0, 1, 12), stop.Token);
            await Assert.That(pid.Samples[0].NetworkProcesses.Single().Traffic?.Role).IsEqualTo(NetworkRole.ManualRelay);
            await Assert.That(pid.Samples[0].TopNetwork.Count).IsEqualTo(0);
            await Assert.That(pid.Samples[0].Devices.Traffic).IsEqualTo(point.Devices.Traffic);
            await Assert.That(history.Read(new(0, 1, 14)).Samples[0].NetworkProcesses.Single().NetworkBitsPerSec).IsNull();
            var idle = history.Read(new(0, 1, 13)).Samples[0].NetworkProcesses.Single();
            await Assert.That(idle.NetworkBitsPerSec).IsEqualTo(0d);
            using var json = JsonDocument.Parse(ConsoleFormatter.ToJson(report.SelectSample(report.SampleKey(point))));
            var sample = json.RootElement.GetProperty("Samples")[0];
            await Assert.That(sample.GetProperty("NetworkProcesses").GetArrayLength()).IsEqualTo(3);
            await Assert.That(sample.GetProperty("Devices").GetProperty("Traffic").GetProperty("Source").GetString()).IsEqualTo("Events");
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    public async Task CombinedFallbackAndManualCorrectionRemainDistinctInHistory()
    {
        var process = Entry(10, new(null, null, NetworkRole.ManualApplication)) with { NetworkBitsPerSec = 80 };
        var restored = new ProcessHistory().Pack([process])[0].Restore();
        await Assert.That(restored.NetworkBitsPerSec).IsEqualTo(80d);
        await Assert.That(restored.Traffic?.Role).IsEqualTo(NetworkRole.ManualApplication);
        await Assert.That(restored.Traffic?.ReceiveBitsPerSec).IsNull();
    }

    [Test]
    [Arguments("network --role relay")]
    [Arguments("network --pid 3 --role other")]
    [Arguments("network --pid 3 --role app --seconds 1")]
    [Arguments("network --seconds 0")]
    [Arguments("network --pid -1")]
    [Arguments("network --pid 15 --pid 16 --role auto")]
    public async Task InvalidNetworkCommandHasNoSideEffects(string command)
    {
        await Assert.That(() => NetworkCommand.Parse(command.Split(' '))).Throws<FormatException>();
    }
}
