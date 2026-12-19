using System.Text.Json;
using KeepPC.Cli;
using KeepPC.Cli.Formatting;
using KeepPC.Cli.Models;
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
    public async Task DiagnosticReportsIncludeNetworkEvenOutsideOtherRankings()
    {
        var sample = Sample();
        var active = NetworkProcess.Measured(sample.Processes);
        var snapshot = new SnapshotReport(sample.CapturedAtUtc, 1, 5, sample.Cpu, sample.Memory,
            [], [], null, [], [], [], [], [])
        { Devices = sample.Devices, NetworkProcesses = active };
        var procs = new ProcsReport(sample.CapturedAtUtc, 5, [], [], [], [], [])
        { Traffic = sample.Devices.Traffic, NetworkProcesses = active };
        foreach (var text in new[] { ConsoleFormatter.FormatSnapshot(snapshot), ConsoleFormatter.FormatProcs(procs) })
        {
            await Assert.That(text).Contains("Приложение test (11) RX=50 TX=0 Σ=50 bit/s");
            await Assert.That(text).Contains("Посредник test (12) RX=200 TX=30 Σ=230 bit/s");
            await Assert.That(text).Contains("Не распределено RX=15 TX=5 Σ=20 bit/s");
        }
        foreach (string json in new[] { ConsoleFormatter.ToJson(snapshot), ConsoleFormatter.ToJson(procs) })
        {
            using var document = JsonDocument.Parse(json);
            var rows = document.RootElement.GetProperty("NetworkProcesses");
            await Assert.That(rows.GetArrayLength()).IsEqualTo(3);
            await Assert.That(rows[0].GetProperty("Traffic").GetProperty("Role").GetString()).IsEqualTo("ManualRelay");
        }
        await Assert.That(NetworkProcess.Measured(sample.Processes, 13).Single().NetworkBitsPerSec).IsEqualTo(0d);
        await Assert.That(NetworkProcess.Measured(sample.Processes, 14).Single().NetworkBitsPerSec).IsNull();
    }

    [Test]
    public async Task DirectionPeaksCanFallOutsideTheTotalRanking()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5), TimeProvider.System);
        history.Append(Sample());
        history.Append(Sample() with { Processes = [Entry(10, new(40, 55)), Entry(11, new(90, 0))] });
        var peaks = history.Read(new(0, 1, 0)).Peaks();
        var first = peaks.Samples.Single(p => p.Sequence == 1);
        var second = peaks.Samples.Single(p => p.Sequence == 2);
        await Assert.That(first.PeakMetrics.Contains("ProcessNetwork")).IsTrue();
        await Assert.That(first.PeakMetrics.Contains("RelayNetwork")).IsTrue();
        await Assert.That(second.PeakMetrics.Contains("ProcessNetworkReceive")).IsTrue();
        await Assert.That(second.PeakMetrics.Contains("ProcessNetworkSend")).IsTrue();
        await Assert.That(second.TopNetwork.Single().Pid).IsEqualTo(10);
        await Assert.That(second.NetworkProcesses.Single(n => n.Pid == 11).Traffic?.ReceiveBitsPerSec).IsEqualTo(90d);
    }

    [Test]
    [Arguments(0)]
    [Arguments(10)]
    [Arguments(12)]
    [Arguments(13)]
    [Arguments(14)]
    [Arguments(20)]
    public async Task UnrankedPeaksRespectProcessAvailabilityAndTrafficRoles(int pid)
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5), TimeProvider.System);
        var sample = Sample();
        for (int i = 0; i < 40; i++)
        {
            var row = Entry(10, new(i % 7, 40 - i)) with
            {
                CpuPct = i % 8,
                HasCpuRate = i != 7,
                ReadKbPerSec = 40 - i,
                WriteKbPerSec = 20,
                HasReadRate = true,
                HasWriteRate = i > 0
            };
            history.Append(sample with
            {
                Processes = [row, Entry(11, new(60, 0)), Entry(12, new(i, 100, NetworkRole.AutomaticRelay)),
                    Entry(13, NetworkTraffic.Idle), Entry(14, null) with { NetworkBitsPerSec = i * 2 }]
            });
        }
        var query = new HistoryQuery(0, 1, pid);
        var expected = history.Read(query).Peaks();
        var actual = history.ReadPeaks(query, CancellationToken.None);
        await Assert.That(ConsoleFormatter.ToJson(actual)).IsEqualTo(ConsoleFormatter.ToJson(expected));
        if (pid == 0)
        {
            await Assert.That(actual.Samples.Single(p => p.PeakMetrics.Contains("ProcessCPU")).Sequence).IsEqualTo(16L);
            await Assert.That(actual.Samples.Single(p => p.PeakMetrics.Contains("ProcessIO")).Sequence).IsEqualTo(2L);
            await Assert.That(actual.Samples.Single(p => p.PeakMetrics.Contains("RelayNetwork")).Sequence).IsEqualTo(40L);
        }
    }

    [Test]
    public async Task TiedPeaksPreserveFirstSampleAndMetricOrder()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5), TimeProvider.System);
        var sample = Sample();
        var row = sample.Processes[0] with { HasCpuRate = true, HasReadRate = true, HasWriteRate = true };
        sample = sample with
        {
            Processes = [row, sample.Processes[2]],
            PhysicalDisks = [new("disk", 1, 2, null, null, null, null)],
            Devices = sample.Devices with { Graphics = [new("gpu", 10, null)] }
        };
        history.Append(sample);
        history.Append(sample);
        var query = new HistoryQuery(0, 1, 0);
        var point = history.ReadPeaks(query, CancellationToken.None).Samples.Single();
        await Assert.That(point.Sequence).IsEqualTo(1L);
        await Assert.That(point.PeakMetrics.SequenceEqual(["CPU", "RAM", "ProcessCPU", "ProcessIO", "DiskRead",
            "GPU", "NetworkReceive", "NetworkSend", "Network", "ProcessNetwork", "ProcessNetworkReceive",
            "ProcessNetworkSend", "RelayNetwork", "DiskWrite"])).IsTrue();
        await Assert.That(() => history.ReadPeaks(query, new CancellationToken(true))).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task OlderCollectorStillShowsItsMeasuredTotals()
    {
        var point = ShellTests.Report(Guid.NewGuid(), 1).Samples.Single() with
        {
            TopNetwork = [Entry(11, null) with { NetworkBitsPerSec = 80 }]
        };
        var text = NetworkFormatter.Format(point);
        await Assert.That(text).Contains("только рейтинг");
        await Assert.That(text).Contains("Процесс test (11) RX=н/д TX=н/д Σ=80 bit/s");
    }

    [Test]
    public async Task HistoryTextExplainsRestoredSamplesAndHidesOnlyDisconnectedAdapters()
    {
        var point = ShellTests.Report(Guid.NewGuid(), 1).Samples.Single() with
        {
            IsRestored = true,
            Devices = new([
                new("LAN", 24, 0, true) { External = true },
                new("Unknown", null, null),
                new("Disconnected", null, null, false) { External = true }
            ], [])
            { Traffic = new(NetworkSource.Events, NetworkTraffic.Idle) }
        };
        var text = NetworkFormatter.Format(point);
        await Assert.That(text).Contains("только общие показатели");
        await Assert.That(text).Contains("LAN RX=24 TX=0");
        await Assert.That(text).Contains("Unknown RX=н/д");
        await Assert.That(text).DoesNotContain("Disconnected");
        await Assert.That(text).Contains(point.NetworkNotice!);
        var report = ShellTests.Report(Guid.NewGuid(), 1) with { Samples = [point] };
        using var json = JsonDocument.Parse(ConsoleFormatter.ToJson(report));
        var record = json.RootElement.GetProperty("Samples")[0];
        await Assert.That(record.GetProperty("Devices").GetProperty("Network").GetArrayLength()).IsEqualTo(3);
        await Assert.That(record.TryGetProperty("NetworkNotice", out _)).IsFalse();
    }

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
