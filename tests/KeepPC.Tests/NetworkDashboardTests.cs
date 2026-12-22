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
    public async Task RelaySlotsStayGroupedAtTheBottomUntilTheFullListOpens()
    {
        var report = Report(Guid.NewGuid(), 1);
        var point = Sample(report.Samples[0]);
        var relay = point.NetworkProcesses[0];
        point = point with { NetworkProcesses = [relay, relay with { Pid = 15, Name = "proxy" }] };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.SetLeaderCount(5);
        page.Display(report with { Samples = [point] });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        var rows = page.Network!.Rows;
        await Assert.That(rows.Where(row => row.DockBottom).Select(row => row.Pid).SequenceEqual([12, 15])).IsTrue();
        await Assert.That(rows.Single(row => row.Divider).Pid).IsEqualTo(15);
        page.SetLeaderCount(3);
        await Assert.That(rows.Single(row => row.DockBottom).Pid).IsEqualTo(12);
        page.Network.Expanded = true;
        await Assert.That(rows.Any(row => row.DockBottom)).IsFalse();
        await Assert.That(rows.Single(row => row.Divider).Pid).IsEqualTo(12);
    }

    [Test]
    public async Task ComparisonFollowsTheCursorAndCountsAllApplicationsOnceRegardlessOfTheList()
    {
        var report = Report(Guid.NewGuid(), 1, 2);
        var first = Sample(report.Samples[0]);
        var second = Sample(report.Samples[1]);
        var proxy = new NetworkProcess(17, "proxy", DateTimeOffset.UnixEpoch, 350, new(250, 100, NetworkRole.ManualRelay));
        second = second with { NetworkProcesses = [.. second.NetworkProcesses, proxy] };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.SetLeaderCount(1);
        page.Display(report with { Samples = [first, second] });
        await Assert.That(page.TrafficComparison).IsNull();
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        var comparison = page.TrafficComparison!;
        await Assert.That(comparison.Physical).IsEqualTo(new NetworkTotals(100, 50));
        await Assert.That(comparison.Applications).IsEqualTo(new NetworkTotals(170, 40));
        await Assert.That(comparison.Notice).IsNull();
        page.Network!.Expanded = true;
        page.Selected = page.Rows.Last(r => r.Metric.Kind == ResourceKind.Network);
        await Assert.That(page.TrafficComparison).IsEqualTo(comparison);
        page.Seek(0);
        await Assert.That(page.TrafficComparison!.Applications).IsEqualTo(new NetworkTotals(90, 20));
        page.Reset();
        await Assert.That(page.TrafficComparison).IsNull();
    }

    [Test]
    [Arguments(NetworkSource.AdministratorRequired)]
    [Arguments(NetworkSource.TraceUnavailable)]
    [Arguments(NetworkSource.EventsLost)]
    [Arguments(NetworkSource.None)]
    public async Task MissingDirectionsLeaveThePhysicalReadingsIntact(NetworkSource source)
    {
        var point = Sample(Report(Guid.NewGuid(), 1).Samples[0]);
        var comparison = NetworkComparison.From(point with { Devices = point.Devices with { Traffic = new(source, null) } });
        await Assert.That(comparison.Physical).IsEqualTo(new NetworkTotals(100, 50));
        await Assert.That(comparison.ApplicationsReceive).IsEqualTo("–");
        await Assert.That(comparison.ApplicationsSend).IsEqualTo("–");
        await Assert.That(comparison.Notice).IsNotNull();
    }

    [Test]
    public async Task ComparisonDistinguishesRestoredHistoryIdleApplicationsAndAMissingDirection()
    {
        var point = Sample(Report(Guid.NewGuid(), 1).Samples[0], onlyRelay: true);
        await Assert.That(NetworkComparison.From(point).Applications).IsEqualTo(new NetworkTotals(0, 0));
        await Assert.That(NetworkComparison.From(point with { IsRestored = true }).Applications).IsEqualTo(default(NetworkTotals));
        var partial = point with
        {
            NetworkProcesses = [new(10, "one", null, 30, new(10, 20)), new(20, "two", null, null, new(20, null))],
            Devices = point.Devices with { Network = [new("LAN", null, 50, true) { External = true }] }
        };
        var comparison = NetworkComparison.From(partial);
        await Assert.That(comparison.Applications).IsEqualTo(new NetworkTotals(30, null));
        await Assert.That(comparison.Physical).IsEqualTo(new NetworkTotals(null, 50));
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
    public async Task HoverKeepsTheVisibleRowsButUsesTheCurrentSampleUntilRelease()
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
        var original = details.Select(row => row.Pid).ToArray();
        page.HoldLeaders(true);
        page.Display(report with { Samples = [initial, next] });
        await Assert.That(details.Select(row => row.Pid).SequenceEqual(original)).IsTrue();
        await Assert.That(details[0].Receive).IsEqualTo("–");
        await Assert.That(details[0].Entry).IsNull();
        await Assert.That(details.Single(row => row.Pid == null).Speed).IsEqualTo(10d);
        await Assert.That(page.LeaderTime).IsEqualTo(next.CapturedAtUtc);
        await Assert.That(page.Network.Expanded).IsTrue();
        page.HoldLeaders(false);
        await Assert.That(ReferenceEquals(ranking, page.Leaders)).IsTrue();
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
    public async Task HoverRefreshesSpeedsUnitsAndPropertiesWithoutFollowingTheNewLeader()
    {
        var report = Report(Guid.NewGuid(), 1, 2, 3);
        var first = Sample(report.Samples[0]);
        var second = Sample(report.Samples[1]);
        var app = second.TopNetwork[0] with { Traffic = new(2500000, 0) };
        var leader = app with { Pid = 10, Name = "new", Traffic = new(5000000, 1000000) };
        var relay = second.NetworkProcesses[0] with
        {
            NetworkBitsPerSec = 4200000,
            Traffic = new(4000000, 200000, NetworkRole.AutomaticRelay)
        };
        second = second with { TopNetwork = [leader, app], NetworkProcesses = [relay] };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.Display(report with { Samples = [first], LastSequence = first.Sequence });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        var network = page.Network!;
        var ids = network.Rows.Select(r => r.Pid).ToArray();
        page.HoldLeaders(true);
        page.Display(report with { Samples = [second], LastSequence = second.Sequence });
        await Assert.That(network.Unit).IsEqualTo("Мбит/с");
        await Assert.That(network.Rows.Select(r => r.Pid).SequenceEqual(ids)).IsTrue();
        await Assert.That(network.Rows[0].Receive).IsEqualTo($"{2.5:0.0}");
        await Assert.That(network.Rows[0].Send).IsEqualTo("0");
        await Assert.That(network.Rows[0].Entry).IsEqualTo(app);
        await Assert.That(network.Rows[^1].Receive).IsEqualTo($"{4:0.0}");
        await Assert.That(network.Rows[^1].Send).IsEqualTo($"{0.2:0.0}");
        await Assert.That(page.LeaderTime).IsEqualTo(second.CapturedAtUtc);
        var third = Sample(report.Samples[2]);
        var idle = app with { Traffic = NetworkTraffic.Idle };
        page.Display(report with { Samples = [third with { TopNetwork = [], NetworkProcesses = [] }], LatestProcesses = [idle] });
        await Assert.That(network.Rows[0].Receive).IsEqualTo("0");
        await Assert.That(network.Rows[0].Entry).IsEqualTo(idle);
        page.Seek(1);
        await Assert.That(network.Rows[0].Entry).IsEqualTo(app);
        page.HoldLeaders(false);
        await Assert.That(network.Rows[0].Entry).IsEqualTo(leader);
    }

    [Test]
    public async Task HoverSurvivesTunnelRemovalUntilTheUserSelectsAnotherAdapter()
    {
        var report = Report(Guid.NewGuid(), 1, 2);
        var first = Sample(report.Samples[0]);
        var second = Sample(report.Samples[1]);
        var leader = second.TopNetwork[0] with { Pid = 10, Name = "download", Traffic = new(800, 200) };
        second = second with
        {
            Devices = second.Devices with { Network = [second.Devices.Network[0]] },
            TopNetwork = [leader],
            NetworkProcesses = [.. NetworkProcess.Measured([leader]), .. second.NetworkProcesses]
        };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.Display(report with { Samples = [first], LastSequence = first.Sequence });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        page.HoldLeaders(true);
        page.Display(report with { Samples = [second] });
        await Assert.That(page.Selected!.Metric.IsExternalNetwork).IsTrue();
        await Assert.That(page.Network!.Rows[0].Pid).IsEqualTo(8);
        await Assert.That(page.Network.Rows[0].Speed).IsEqualTo(200d);
        page.Selected = page.Rows.Single(r => r.Metric.AdapterName == "LAN");
        await Assert.That(page.Network.Rows[0].Pid).IsEqualTo(10);
    }

    [Test]
    public async Task HoverCannotTransferTrafficOrPropertiesToAnotherLaunch()
    {
        var report = Report(Guid.NewGuid(), 1, 2);
        var first = Sample(report.Samples[0]);
        var second = Sample(report.Samples[1]);
        var replacement = second.TopNetwork[0] with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(1) };
        second = second with
        {
            TopNetwork = [replacement],
            NetworkProcesses = [new(8, replacement.Name, replacement.StartedAtUtc, 200, replacement.Traffic),
                new(9, "other", null, 3600, new(1200, 2400))]
        };
        var page = new DashboardViewModel(new ClipboardDouble(), new());
        page.Display(report with { Samples = [first], LastSequence = first.Sequence });
        page.Selected = page.Rows.First(r => r.Metric.IsExternalNetwork);
        page.HoldLeaders(true);
        page.Display(report with { Samples = [second], LatestProcesses = [replacement] });
        var rows = page.Network!.Rows;
        await Assert.That(rows[0].Entry).IsNull();
        await Assert.That(rows[0].Speed).IsNull();
        await Assert.That(rows[1].Receive).IsEqualTo("–");
        page.HoldLeaders(false);
        await Assert.That(rows[0].Entry).IsEqualTo(replacement);
    }

    [Test]
    [Arguments(null, 1d, null)]
    [Arguments(0d, 1d, null)]
    [Arguments(100d, 100d, 50d)]
    [Arguments(378000d, 400000d, 200000d)]
    [Arguments(25000000d, 25000000d, 12500000d)]
    [Arguments(50000000d, 50000000d, 25000000d)]
    [Arguments(50000001d, 75000000d, 37500000d)]
    [Arguments(62500000d, 75000000d, 37500000d)]
    [Arguments(75000001d, 100000000d, 50000000d)]
    [Arguments(100000001d, 150000000d, 75000000d)]
    [Arguments(1250000000d, 1500000000d, 750000000d)]
    public async Task NetworkScaleCoversTheFasterDirection(double? speed, double maximum, double? mark)
    {
        var sample = Report(Guid.NewGuid(), 1).Samples[0] with { Devices = new([new("LAN", speed / 2, speed, true)], []) };
        var row = new ResourceRow(Metric.Available(sample).Last(), "network", null);
        row.Update([sample]);
        var sent = row.Plot([sample], row.Fields.Modes.Single(m => m.Key == "send"), 0, null);
        await Assert.That(row.Chart!.Maximum).IsEqualTo(maximum);
        await Assert.That(row.Chart.SpeedMark).IsEqualTo(mark);
        await Assert.That(sent.Maximum).IsEqualTo(maximum);
        await Assert.That(sent.SpeedMark).IsEqualTo(mark);
    }

    [Test]
    public async Task NetworkMarkKeepsTheMiddleOfTheVisibleRangeAcrossGapsAndSelection()
    {
        var series = new ChartSeries("Chart.Receive", [62500000, null, 40, 10], [], 75000000, -1)
        { SpeedScale = true, BreakBefore = i => i == 3 };
        await Assert.That(series.SpeedMark).IsEqualTo(37500000d);
        await Assert.That((series with { Cursor = 1 }).SpeedMark).IsEqualTo(37500000d);
        await Assert.That((series with { Cursor = 0 }).SpeedMark).IsEqualTo(37500000d);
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
        await Assert.That(page.Network.Notice).Contains("потеряна");
        await Assert.That(page.Network.Rows.Single().Receive).IsEqualTo("–");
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
