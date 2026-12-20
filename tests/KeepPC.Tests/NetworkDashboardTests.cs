using System.Collections.Specialized;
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
        await Assert.That(selected.Rows.Single().Pid).IsEqualTo(8);
        await Assert.That(selected.HasAdditional).IsTrue();
        selected.Expanded = true;
        await Assert.That(selected.Rows.Single(r => r.IsRelay).Pid).IsEqualTo(12);
        await Assert.That(selected.Rows.Select(r => r.Pid).SequenceEqual([8, 9, null, 12])).IsTrue();
        await Assert.That(selected.Unit).IsEqualTo("бит/с");
        await Assert.That(selected.HasDirections).IsTrue();
        await Assert.That(page.Leaders[0].Reading!.Receive).IsEqualTo($"{80:0.0}");
        await Assert.That(page.Leaders[0].Reading!.Send).IsEqualTo($"{20:0.0}");
        await Assert.That(selected.Rows[1].Send).IsEqualTo("0");
        var readings = selected.Rows.ToArray();
        page.Selected = page.Rows.Last(r => r.Metric.Kind == ResourceKind.Network);
        await Assert.That(page.Network!.Rows.SequenceEqual(readings)).IsTrue();
        page.CycleResource(1);
        await Assert.That(page.Network).IsNull();
    }

    [Test]
    [Arguments(1, true, 1)]
    [Arguments(3, true, 2)]
    [Arguments(3, false, 3)]
    [Arguments(5, true, 4)]
    [Arguments(10, true, 9)]
    public async Task RowsRespectTheSharedLimitBeforeAndAfterExpansion(int limit, bool active, int apps)
    {
        var report = Report(Guid.NewGuid(), 1);
        var point = Sample(report.Samples[0]);
        var entries = Enumerable.Range(1, 11)
            .Select(i => point.TopNetwork[0] with { Pid = i, Traffic = new(100 - i, 0) }).ToArray();
        var relay = point.NetworkProcesses[0] with
        {
            Traffic = new(0, active ? 500 : 0, NetworkRole.ManualRelay),
            NetworkBitsPerSec = active ? 500 : 0
        };
        var processes = entries.Select(p => new NetworkProcess(p.Pid, p.Name, p.StartedAtUtc, p.NetworkBitsPerSec, p.Traffic));
        point = point with { TopNetwork = entries, NetworkProcesses = [.. processes, relay] };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.SetLeaderCount(limit);
        page.Display(report with { Samples = [point] });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        var network = page.Network!;
        var visible = network.Rows.ToArray();
        await Assert.That(visible.Length).IsEqualTo(limit);
        await Assert.That(visible.Count(r => r.Entry != null)).IsEqualTo(apps);
        await Assert.That(visible[^1].Divider).IsEqualTo(apps < limit);
        await Assert.That(network.ToggleText).IsEqualTo($"Ещё {13 - limit}");
        network.Expanded = true;
        await Assert.That(network.Rows.Count).IsEqualTo(13);
        await Assert.That(network.Rows.Select(r => r.Pid).Distinct().Count()).IsEqualTo(13);
        await Assert.That(network.Rows[^1].IsRelay).IsTrue();
        await Assert.That(network.Rows[^1].Divider).IsTrue();
        network.Expanded = false;
        await Assert.That(network.Rows.SequenceEqual(visible)).IsTrue();
    }

    [Test]
    public async Task NetworkRatesAreIndependentOfTheOptionalSumAndAdapterDetails()
    {
        var report = Report(Guid.NewGuid(), 1);
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.Display(report with { Samples = [Sample(report.Samples[0])] });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        await Assert.That(page.Cards.Select(c => c.RateKey).SequenceEqual(["receive", "send"])).IsTrue();
        var sum = page.Selected.Fields.Cards.Single(c => c.Key == "sum");
        page.SetCard(sum, true);
        await Assert.That(page.Cards[2].Value).IsEqualTo(Metric.Speed(150));
        page.Selected = page.Rows.Last(r => r.Metric.Kind == ResourceKind.Network);
        await Assert.That(page.Cards.Any(c => c.Title == "Подключение")).IsTrue();
        await Assert.That(page.Cards.Take(3).Select(c => c.RateKey).SequenceEqual(["receive", "send", "sum"])).IsTrue();
        page.Selected = page.Rows[0];
        await Assert.That(page.Cards.All(c => c.RateKey == null)).IsTrue();
    }

    [Test]
    public async Task LiveRankUpdatesKeepTheListAndOpenTheProcessFromTheVisibleSample()
    {
        var report = Report(Guid.NewGuid(), 1, 2);
        var initial = Sample(report.Samples[0]);
        var next = Sample(report.Samples[1]);
        var leader = next.TopNetwork[0] with { Pid = 10, Name = "upload" };
        next = next with
        {
            TopNetwork = [leader],
            NetworkProcesses = [new(10, "upload", leader.StartedAtUtc, leader.NetworkBitsPerSec, leader.Traffic)]
        };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.Display(report with { Samples = [initial], LastSequence = initial.Sequence });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        var ranking = page.Leaders;
        var details = page.Network!.Rows;
        page.Network.Expanded = true;
        List<NotifyCollectionChangedAction> changes = [];
        ((INotifyCollectionChanged)ranking).CollectionChanged += (_, e) => changes.Add(e.Action);
        page.HoldLeaders(true);
        page.Display(report with { Samples = [initial, next] });
        await Assert.That(page.Leaders.Single().Entry.Pid).IsEqualTo(8);
        await Assert.That(details[1].Pid).IsEqualTo(9);
        await Assert.That(changes.Count).IsEqualTo(0);
        page.HoldLeaders(false);
        await Assert.That(ReferenceEquals(ranking, page.Leaders)).IsTrue();
        await Assert.That(changes.Single()).IsEqualTo(NotifyCollectionChangedAction.Replace);
        await Assert.That(page.Leaders.Single().Entry).IsEqualTo(leader);
        await Assert.That(page.LeaderTime).IsEqualTo(next.CapturedAtUtc);
        await Assert.That(ReferenceEquals(details, page.Network!.Rows)).IsTrue();
        await Assert.That(details.Count).IsEqualTo(2);
        await Assert.That(details[0].Entry).IsEqualTo(leader);
        await Assert.That(page.Network.Expanded).IsFalse();
        await Assert.That(page.Network.HasAdditional).IsFalse();
        await Assert.That(page.Network.Unattributed!.Speed).IsEqualTo(10d);
        await Assert.That(details.Any(r => r.IsRelay)).IsFalse();
    }

    [Test]
    [Arguments(0d, null)]
    [Arguments(100d, 50d)]
    [Arguments(19100000d, 9600000d)]
    [Arguments(378000d, 190000d)]
    [Arguments(58286460d, 29000000d)]
    public async Task NetworkMarkUsesTheFasterDirection(double speed, double? expected)
    {
        var sample = Report(Guid.NewGuid(), 1).Samples[0] with { Devices = new([new("LAN", speed / 2, speed, true)], []) };
        var row = new ResourceRow(Metric.Available(sample).Last(), "network", null);
        row.Update([sample]);
        await Assert.That(row.Chart!.SpeedMark).IsEqualTo(expected);
        await Assert.That(row.Plot([sample], row.Fields.Modes.Single(m => m.Key == "send"), 0, null).SpeedMark).IsEqualTo(expected);
    }

    [Test]
    [Arguments(0, 29000000d)]
    [Arguments(2, 29000000d)]
    [Arguments(3, 38000d)]
    [Arguments(4, 60000d)]
    [Arguments(-1, 60000d)]
    public async Task SpeedMarkFollowsThreeSamplesEndingAtTheCursorWithoutDroppingThePeak(int cursor, double expected)
    {
        var series = new ChartSeries("Chart.Receive", [58286460, 76280, 20240, 43240, 41300],
            [0, 0, 0, 0, 119210], 58286460, cursor)
        { SpeedScale = true };
        await Assert.That(series.SpeedMark).IsEqualTo(expected);
        await Assert.That(series.Maximum).IsEqualTo(58286460d);
    }

    [Test]
    public async Task SpeedMarkStaysWithinTheCurrentRunAndDistinguishesMissingData()
    {
        var series = new ChartSeries("Chart.Receive", [8000, null, 40, 10], [], 8000, -1) { SpeedScale = true };
        await Assert.That(series.SpeedMark).IsEqualTo(20d);
        await Assert.That((series with { Cursor = 1 }).SpeedMark).IsNull();
        await Assert.That((series with { BreakBefore = i => i == 3 }).SpeedMark).IsEqualTo(5d);
        await Assert.That((series with { SpeedScale = false }).SpeedMark).IsNull();
    }

    [Test]
    public async Task MissingDirectionsKeepTheReportedTotalAndKnownZeroIsAReading()
    {
        var reading = new NetworkReading("legacy", 7, 120, null);
        await Assert.That(reading.TotalOnly).IsTrue();
        await Assert.That(reading.Total).IsEqualTo($"Всего {Metric.Speed(120)}");
        var partial = reading with { Traffic = new(0, null) };
        await Assert.That(partial.TotalOnly).IsFalse();
        await Assert.That(partial.Send).IsEqualTo("–");
        await Assert.That(partial.Receive).IsEqualTo("0");
    }

    [Test]
    public async Task RowsShareUnitsAndSmallTrafficNeverRoundsToZero()
    {
        var point = Sample(Report(Guid.NewGuid(), 1).Samples[0]);
        var traffic = new NetworkTraffic(10000000, 1, NetworkRole.AutomaticRelay);
        var scale = NetworkBreakdown.Scale(point with
        {
            NetworkProcesses = [new(4, "VPN", null, traffic.TotalBitsPerSec, traffic)]
        });
        var row = new NetworkReading("VPN", 4, traffic.TotalBitsPerSec, traffic, scale.Divisor);
        await Assert.That(scale.Label).IsEqualTo("Мбит/с");
        await Assert.That(row.Receive).IsEqualTo($"{10:0.0}");
        await Assert.That(row.Send).IsEqualTo($"<{0.1:0.0}");
        await Assert.That(row.Hint).Contains(Metric.Speed(1));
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
        await Assert.That(page.Network!.Rows.Single().IsRelay).IsTrue();
        await Assert.That(page.EmptyLeaders).IsEqualTo("Нет данных о приложениях");
        await Assert.That(page.Network.Notice).IsNull();
        page.HoldLeaders(false);
        await Assert.That(page.Network!.HasDetails).IsFalse();
        await Assert.That(page.Network.HasDirections).IsFalse();
        await Assert.That(page.Network.Unit).IsEqualTo("");
        await Assert.That(page.Network.Notice).Contains("потеряна");
        await Assert.That(page.Network.Unattributed).IsNull();
        page.Reset();
        await Assert.That(page.Network).IsNull();
    }
}
