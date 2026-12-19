using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Testing;

namespace KeepPC.Tests;

public sealed class ProcessNetworkPageTests
{
    private static ProcessLiveEntry Entry(int pid, double? rx, double? tx, NetworkRole role = NetworkRole.None) =>
        new(pid, 0, "client", "", true, 0, 100, 120, 10, 4, 0, 0, 0, 0)
        { StartedAtUtc = DateTimeOffset.UnixEpoch, Traffic = new(rx, tx, role) };

    private static HistoryPoint Point => ShellTests.Report(Guid.NewGuid(), 1).Samples[0] with
    {
        Devices = new([new("LAN", 800, 200, true) { External = true }, new("TUN", 700, 100, true) { External = false }], [])
        { Traffic = new(NetworkSource.Events, new(5, 15)) }
    };

    private static string Cell(ProcessRow row, string key) => row.Cells.Single(c => c.Key == key).Text;

    [Test]
    [Arguments("NetworkReceive", "2")]
    [Arguments("NetworkSend", "1")]
    [Arguments("Network", "1")]
    public async Task DirectionsSortNumericallyAndPersistIndependently(string key, string first)
    {
        var settings = new MemorySettings();
        var page = new ProcessesViewModel(settings);
        page.Columns.Single(c => c.Key == key).Visible = true;
        page.SortCommand.Execute(key);
        page = new(settings);
        page.Display([Entry(1, 200, 8200), Entry(2, 2600, 400), Entry(3, null, null)], Point, new HashSet<int>());
        await Assert.That(page.Rows[0].Pid).IsEqualTo(first);
        await Assert.That(page.Rows[^1].Pid).IsEqualTo("3");
        await Assert.That(page.Rows[^1].Unattributed).IsFalse();
        await Assert.That(page.Rows.Single(row => row.Unattributed).Instance).IsNull();
        await Assert.That(page.VisibleColumns.Count(c => c.Key.StartsWith("Network", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(page.VisibleColumns.Single(c => c.Key == key).Total).IsEqualTo(Metric.Speed(key switch
        {
            "NetworkReceive" => 800,
            "NetworkSend" => 200,
            _ => 1000
        }));
        page.SortCommand.Execute(key);
        await Assert.That(page.Rows[^1].Pid).IsEqualTo("3");
    }

    [Test]
    [Arguments("Сеть", 100, 40)]
    [Arguments("Приём", 80, 10)]
    [Arguments("Отправка", 20, 30)]
    public async Task ComparisonUsesTheSameRatesAndPreservesMissingDirections(string title, double first, double second)
    {
        var settings = new MemorySettings();
        var view = new ProcessComparison(settings);
        var row = view.Options.Rows.Single(m => m.Title == title);
        await Assert.That(row.Visible).IsFalse();
        row.Visible = true;
        view.MetricIndex = view.Options.Rows.ToList().IndexOf(row);
        view = new(settings);
        var point = Point;
        var details = new Dictionary<int, ProcessDetail>();
        view.Observe([Entry(10, 80, 20), Entry(12, 10, 30, NetworkRole.AutomaticRelay)], point, details, false);
        await Assert.That(view.NetworkNotice).IsNull();
        await Assert.That(view.Columns[0].Stats.Values[^1].Text).IsEqualTo(Metric.Speed(first));
        await Assert.That(view.Columns[1].Stats.Peak).IsEqualTo(Metric.Speed(second));
        var next = point with
        {
            Sequence = point.Sequence + 1,
            CapturedAtUtc = point.CapturedAtUtc.AddSeconds(1),
            Devices = point.Devices with { Traffic = new(NetworkSource.EventsLost, null) }
        };
        view.Observe([Entry(10, null, null) with { NetworkBitsPerSec = 60 }, Entry(12, null, null)], next, details, false);
        await Assert.That(view.NetworkNotice).Contains("потеряна");
        await Assert.That(view.Columns[0].Stats.Chart.Values[^1]).IsEqualTo(title == "Сеть" ? 60d : (double?)null);
        await Assert.That(view.Columns[1].Stats.Values[^1].Text).IsEqualTo("–");
        view.Options.ResetCommand.Execute(null);
        await Assert.That(view.Options.Rows.Any(m => m.Network && m.Visible)).IsFalse();
        view.Reset();
        await Assert.That(view.NetworkNotice).IsNull();
    }

    [Test]
    public async Task MeasuredTrafficWithoutAPidRespectsPinsAndFilters()
    {
        var page = new ProcessesViewModel();
        page.Columns.Single(c => c.Key == "Network").Visible = true;
        page.SortCommand.Execute("Network");
        page.Display([Entry(9, 0, 0), Entry(10, 5, 1)], Point, new HashSet<int>());
        page.PinCommand.Execute(page.Rows.Single(row => row.Pid == "9"));
        await Assert.That(page.Rows[0].Pinned).IsTrue();
        await Assert.That(page.Rows[1].Unattributed).IsTrue();
        page.Search = "client";
        await Assert.That(page.Rows.Count).IsEqualTo(2);
        page.Search = "распределено";
        await Assert.That(page.Rows.Single().Unattributed).IsTrue();
    }

    [Test]
    public async Task SameNamedRelayIsNeverIncludedInApplicationShare()
    {
        var page = new ProcessesViewModel();
        var column = page.Columns.Single(c => c.Key == "Network");
        column.Visible = column.Percent = true;
        page.Display([Entry(1, 40, 10), Entry(2, 30, 0), Entry(3, 160, 40, NetworkRole.AutomaticRelay)], Point, new HashSet<int>());
        var relay = page.Rows.Single(row => row.Relay);
        var app = page.Rows.Single(row => row.Group != null);
        var unknown = page.Rows.Single(row => row.Unattributed);
        await Assert.That(Cell(app, "Network")).IsEqualTo($"{80:0.0}%");
        await Assert.That(Cell(unknown, "Network")).IsEqualTo($"{20:0.0}%");
        await Assert.That(Cell(relay, "Network")).IsEqualTo(Metric.Speed(200));
        await Assert.That(unknown.Heading).IsFalse();
        await Assert.That(page.SampleFor(unknown)).IsNull();
        page.ExpandCommand.Execute(app.Group);
        await Assert.That(page.Rows.Count(row => row.Child)).IsEqualTo(2);
        page.PinnedOnly = true;
        await Assert.That(page.Rows.Count).IsEqualTo(0);
    }

    [Test]
    public async Task LimitedModeNeverConvertsAnUnavailableDirectionToZero()
    {
        var page = new ProcessesViewModel();
        var rx = page.Columns.Single(c => c.Key == "NetworkReceive");
        var point = Point with { Devices = Point.Devices with { Traffic = new(NetworkSource.AdministratorRequired, null) } };
        page.Display([Entry(10, null, null) with { NetworkBitsPerSec = 80 }], point, new HashSet<int>());
        await Assert.That(page.NetworkNotice).IsNull();
        rx.Visible = true;
        await Assert.That(page.NetworkNotice).Contains("администратора");
        await Assert.That(Cell(page.Rows.Single(row => !row.Heading), rx.Key)).IsEqualTo("–");
        page.Display([Entry(10, 0, 40)], Point, new HashSet<int>());
        await Assert.That(page.NetworkNotice).IsNull();
        await Assert.That(Cell(page.Rows.Single(row => row.Pid == "10"), rx.Key)).IsEqualTo(Metric.Speed(0));
    }
}
