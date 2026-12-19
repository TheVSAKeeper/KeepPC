using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Tests.ShellTests;

namespace KeepPC.Tests;

public sealed class NetworkDashboardTests
{
    private static HistoryPoint Sample(HistoryPoint point, bool onlyRelay = false)
    {
        var entry = new ProcessLiveEntry(8, 0, "client", "", true, 0, 0, 0, null, 1, 0, 0, 0, 0)
        {
            StartedAtUtc = DateTimeOffset.UnixEpoch,
            Traffic = new(80 * point.Sequence, 20 * point.Sequence)
        };
        var relay = new NetworkProcess(12, "tunnel", DateTimeOffset.UnixEpoch, 500, new(400, 100, NetworkRole.AutomaticRelay));
        return point with
        {
            Devices = new([new("LAN", 100, 50, true) { External = true }, new("TUN", 110, 30, true) { External = false }], [])
            { Traffic = new(NetworkSource.Events, onlyRelay ? null : new(2 * point.Sequence, 3 * point.Sequence)) },
            TopNetwork = onlyRelay ? [] : [entry],
            NetworkProcesses = onlyRelay ? [relay] :
                [relay, new(entry.Pid, entry.Name, entry.StartedAtUtc, entry.NetworkBitsPerSec, entry.Traffic),
                    new(9, "other", null, 10, new(10, 0))]
        };
    }

    [Test]
    public async Task HistoryCursorKeepsDirectionsRolesAndProcessesBeyondTheRanking()
    {
        var report = Report(Guid.NewGuid(), 1, 2);
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.SetLeaderCount(1);
        page.Display(report with { Samples = report.Samples.Select(p => Sample(p)).ToArray() });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        await Assert.That(page.Leaders.Single().Value).IsEqualTo(Metric.Speed(200));
        await Assert.That(page.Network!.Unattributed!.Speed).IsEqualTo(10d);
        page.Seek(0);
        await Assert.That(page.Leaders.Single().Value).IsEqualTo(Metric.Speed(100));
        var selected = page.Network!;
        await Assert.That(selected.Unattributed!.Speed).IsEqualTo(5d);
        await Assert.That(selected.Relays.Single().Pid).IsEqualTo(12);
        await Assert.That(selected.Details.Select(r => r.Pid).SequenceEqual([8, 9, null, 12])).IsTrue();
        await Assert.That(selected.Details.First().Receive).IsEqualTo($"Приём {Metric.Speed(80)}");
        await Assert.That(selected.Details.First().Send).IsEqualTo($"Отправка {Metric.Speed(20)}");
        page.Selected = page.Rows.Last(r => r.Metric.Kind == ResourceKind.Network);
        await Assert.That(page.Network!.Details.SequenceEqual(selected.Details)).IsTrue();
        page.CycleResource(1);
        await Assert.That(page.Network).IsNull();
    }

    [Test]
    public async Task PointingAtARelayHoldsTheSampleWhenNoApplicationsAreActive()
    {
        var report = Report(Guid.NewGuid(), 1, 2);
        var first = Sample(report.Samples[0], onlyRelay: true);
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.Display(report with { Samples = [first], LastSequence = first.Sequence });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        page.HoldLeaders(true);
        var next = Sample(report.Samples[1]);
        next = next with
        {
            TopNetwork = [],
            NetworkProcesses = [],
            Devices = next.Devices with { Traffic = new(NetworkSource.EventsLost, null) }
        };
        page.Display(report with { Samples = [first, next] });
        await Assert.That(page.Network!.HasRelays).IsTrue();
        await Assert.That(page.Network.Notice).IsNull();
        page.HoldLeaders(false);
        await Assert.That(page.Network!.HasDetails).IsFalse();
        await Assert.That(page.Network.Notice).Contains("потеряна");
        await Assert.That(page.Network.Unattributed).IsNull();
        page.Reset();
        await Assert.That(page.Network).IsNull();
    }
}
