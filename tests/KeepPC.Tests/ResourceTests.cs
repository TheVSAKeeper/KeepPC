using System.Diagnostics;
using KeepPC.Core;
using KeepPC.Windows;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Tests.ShellTests;

namespace KeepPC.Tests;

public sealed class ResourceTests
{
    [Test]
    [Arguments(ResourceKind.Cpu, "Cpu")]
    [Arguments(ResourceKind.Memory, "Memory")]
    [Arguments(ResourceKind.Network, "Receive")]
    [Arguments(ResourceKind.Graphics, "Graphics")]
    [Arguments(ResourceKind.Disk, "Disk")]
    internal async Task ResourceKindsPreserveCardSettings(ResourceKind kind, string group)
    {
        var metric = new Metric("test", "test", kind, _ => null);
        await Assert.That(metric.CardGroup).IsEqualTo(group);
        await Assert.That(metric.BrushKey).IsEqualTo("Chart." + group);
    }

    [Test]
    public async Task MovingChartsOnlyProjectNewPointsAndKeepPublishedValues()
    {
        var points = Report(Guid.NewGuid(), Enumerable.Range(1, 350).ToArray()).Samples.ToArray();
        int reads = 0;
        double? Read(KeepPC.Monitor.HistoryPoint point)
        {
            reads++;
            return point.Sequence % 7 == 0 ? null : point.Sequence;
        }
        var original = ChartValues.Project(points[..130], Read, null);
        var chart = original;
        for (int i = 1; i <= 220; i++)
            chart = ChartValues.Project(points[i..(i + 130)], Read, chart);
        await Assert.That(reads).IsEqualTo(350);
        await Assert.That(original.SequenceEqual(points[..130].Select(Read))).IsTrue();
        await Assert.That(chart.SequenceEqual(points[220..].Select(Read))).IsTrue();
        var expanded = ChartValues.Project(points, Read, chart);
        await Assert.That(expanded.SequenceEqual(points.Select(Read))).IsTrue();
        var other = ChartValues.Project(points, p => -p.Sequence, expanded);
        await Assert.That(other[0]).IsEqualTo(-1d);
    }

    [Test]
    public async Task ChartGapsMoveWithTheWindowWithoutChangingPreviousFrames()
    {
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        var points = Report(first, 1, 2, 3, 4, 5, 6, 7).Samples.Select(p => p with
        {
            StartsCollectorRun = p.Sequence is 1 or 3,
            SourceSessionId = p.Sequence < 5 ? first : next
        }).ToArray();
        static double? Read(KeepPC.Monitor.HistoryPoint point) => point.Sequence;
        var original = ChartValues.Project(points[..4], Read, null);
        var moved = ChartValues.Project(points[1..6], Read, original);
        var last = ChartValues.Project(points[4..], Read, moved);
        await Assert.That(Enumerable.Range(0, original.Count).Where(original.BreakBefore!).SequenceEqual([2])).IsTrue();
        await Assert.That(Enumerable.Range(0, moved.Count).Where(moved.BreakBefore!).SequenceEqual([1, 3])).IsTrue();
        await Assert.That(last.BreakBefore).IsNull();
    }

    [Test]
    public async Task ProcessorChartsDropExpiredCoresAndKeepMissingIntervals()
    {
        var points = Report(Guid.NewGuid(), 1, 2, 3, 4).Samples.Select(p => p with
        {
            Cpu = p.Cpu with { Processors = p.Sequence == 3 ? [] : [new(0, p.Sequence == 1 ? 0 : 1, p.Sequence)] }
        }).ToArray();
        var original = ChartValues.Processors(points[..3], null);
        var chart = new ChartSeries("Chart.Cpu", [], [], 100, -1) { Processors = original };
        var next = ChartValues.Processors(points[1..], chart);
        await Assert.That(next.Single().Number).IsEqualTo(1);
        await Assert.That(next[0].Values.SequenceEqual([2d, null, 4d])).IsTrue();
        await Assert.That(original[1].Values.SequenceEqual([null, 2d, null])).IsTrue();
    }

    [Test]
    public async Task ProcessorProbeOnlyReclaimsReleasedSessionNames()
    {
        string name = $"KeepPC-tests-{Guid.NewGuid():N}";
        static Task<ProcessorMeasurement> MeasureAsync() => Task.FromResult(new ProcessorMeasurement(0, 0, null, null, []));
        var competing = await ProcessorTrace.RunExclusiveAsync(name, 0, () => ProcessorTrace.RunExclusiveAsync(name, 0, MeasureAsync));
        await Assert.That(competing.Unavailable).IsNotNull();
        var next = await ProcessorTrace.RunExclusiveAsync(name, 0, MeasureAsync);
        await Assert.That(next.Unavailable).IsNull();
    }

    [Test]
    public async Task ProcessorProbeCreditsOnlyCompleteMatchingIntervals()
    {
        var activity = new ProcessorIntervals();
        activity.Switch(-15, 2, 4, 8, 7);
        activity.Switch(2, 8, 7, 0, 0);
        activity.Switch(10, 4, 2, 1, 7);
        activity.Switch(15, 1, 7, 0, 0);
        activity.Switch(20, 0, 0, 8, 2);
        activity.Switch(30, 9, 2, 1, 7);
        activity.Switch(35, 1, 8, 1, 7);
        activity.Switch(37, 1, 7, 3, -1);
        activity.Switch(40, 3, -1, 1, 7);
        activity.Switch(998, 0, 0, 1, 7);
        activity.Switch(3710, 1, 7, 0, 0);
        await Assert.That(activity.Milliseconds.Single()).IsEqualTo(new KeyValuePair<int, double>(7, 11));
    }

    [Test]
    public async Task PropertyPauseCanBeLatchedWhileShiftIsHeld()
    {
        using var process = Process.GetCurrentProcess();
        var time = DateTimeOffset.UtcNow;
        var entry = new ProcessLiveEntry(process.Id, 0, "Test", "", false, 1, 2, 3, null, 1, 0, 0, 0, 0)
        { StartedAtUtc = new DateTimeOffset(process.StartTime) };
        var readings = new ProcessReadings(entry, time);
        readings.Update(time, [entry]);
        readings.SetShiftPause(true);
        var next = entry with { Threads = 12 };
        readings.Update(time.AddSeconds(1), [next]);
        await Assert.That(readings.Cards.Single(c => c.Title == "Потоки").Value).IsEqualTo("1");
        readings.TogglePauseCommand.Execute(null);
        readings.SetShiftPause(false);
        readings.Update(time.AddSeconds(2), []);
        readings.Clear("Нет связи");
        await Assert.That(readings.Paused).IsTrue();
        await Assert.That(readings.Cards.Single(c => c.Title == "Потоки").Value).IsEqualTo("1");
        readings.TogglePauseCommand.Execute(null);
        await Assert.That(readings.Status).IsEqualTo("Нет связи");
        await Assert.That(readings.Cards.Count).IsEqualTo(readings.OriginalCards.Length);
        await Assert.That(readings.Cards.All(c => c.Value == "–")).IsTrue();
        readings.Update(time.AddSeconds(3), [next]);
        await Assert.That(readings.Cards.Single(c => c.Title == "Потоки").Value).IsEqualTo("12");
        await Assert.That(readings.OriginalCards.Single(c => c.Title == "Потоки").Value).IsEqualTo("1");
        readings.Update(time.AddSeconds(4), [entry with { StartedAtUtc = time.AddSeconds(2) }]);
        await Assert.That(readings.UseOriginal).IsTrue();
        await Assert.That(readings.CanUseCurrent).IsFalse();
        readings.Update(time.AddSeconds(5), [entry with { StartedAtUtc = null }]);
        await Assert.That(readings.Cards.Single(c => c.Title == "Потоки").Value).IsEqualTo("12");
    }

    [Test]
    [Arguments("≈ 5,10 ГГц", "≈ ", "5,10", " ГГц")]
    [Arguments("9,3 %", "", "9,3", " %")]
    [Arguments("299", "", "299", "")]
    [Arguments("100,5 МБ/с", "", "100,5", " МБ/с")]
    [Arguments("0 д 01:30:00", "", "0 д 01:30:00", "")]
    [Arguments("Graphics Adapter", "", "Graphics Adapter", "")]
    public async Task CardKeepsReadingAndSeparatesUnits(string value, string prefix, string number, string unit)
    {
        var card = new ResourceCard("Показатель", value);
        await Assert.That((card.Prefix, card.Amount, card.Unit)).IsEqualTo((prefix, number, unit));
        await Assert.That(card.Prefix + card.Amount + card.Unit).IsEqualTo(card.Value);
    }

    [Test]
    public async Task DashboardKeepsUnchangedCardsWhenReadingNewSamplesAndSeeking()
    {
        var session = Guid.NewGuid();
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        dashboard.Display(Report(session, 1));
        var cards = dashboard.Cards;
        var stable = cards.Single(c => c.Title == "Логические ЦП");
        var primary = cards.Single(c => c.Primary);
        var first = primary.Value;
        List<string?> changes = [];
        primary.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        dashboard.Display(Report(session, 1, 2));
        await Assert.That(ReferenceEquals(cards, dashboard.Cards)).IsTrue();
        await Assert.That(ReferenceEquals(stable, cards.Single(c => c.Title == stable.Title))).IsTrue();
        await Assert.That(ReferenceEquals(primary, cards.Single(c => c.Primary))).IsTrue();
        await Assert.That(changes.Order().SequenceEqual(["Amount", "Value"])).IsTrue();
        await Assert.That(cards.Single(c => c.Primary).Value).IsEqualTo($"{2:0.0} %");
        dashboard.Seek(0);
        await Assert.That(cards.Single(c => c.Primary).Value).IsEqualTo(first);
        await Assert.That(ReferenceEquals(primary, cards.Single(c => c.Primary))).IsTrue();
        dashboard.Reset();
        await Assert.That(cards).IsEmpty();
    }

    [Test]
    public async Task CardNotifiesOnlyChangedTextAndReplacesDifferentFields()
    {
        var card = new DashboardCard(new("Частота", "≈ 5 ГГц"));
        List<string?> changes = [];
        card.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var next = new ResourceCard("Частота", "5 МГц");
        await Assert.That(ReferenceEquals(card, card.Update(next))).IsTrue();
        await Assert.That(changes.Order().SequenceEqual(["Prefix", "Unit", "Value"])).IsTrue();
        changes.Clear();
        card.Update(next);
        await Assert.That(changes).IsEmpty();
        var replacement = card.Update(new("Объём", "1024 МБ", DisplayValue: "1 ГБ"));
        await Assert.That(ReferenceEquals(card, replacement)).IsFalse();
        await Assert.That(replacement.Value).IsEqualTo("1024 МБ");
        await Assert.That(replacement.Amount + replacement.Unit).IsEqualTo("1 ГБ");
        await Assert.That(card.Title).IsEqualTo("Частота");
    }

    [Test]
    [Arguments(0d, null)]
    [Arguments(121.9, null)]
    [Arguments(1024d, 1d)]
    [Arguments(1685.3, 1.65)]
    public async Task GraphicsCardKeepsOriginalReadingAndShortCaption(double mb, double? expectedGb)
    {
        var report = Report(Guid.NewGuid(), 1);
        var point = report.Samples[0] with { Devices = new([], [new("gpu", 3.5, mb, SharedMb: 121.9)]) };
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        dashboard.Display(report with { Samples = [point] });
        dashboard.Selected = dashboard.Rows[^1];
        var card = dashboard.Cards.Single(c => c.Title == "Выделенная память");
        await Assert.That(card.Caption).IsEqualTo("Выделенная");
        await Assert.That(card.Value).IsEqualTo($"{mb:0.0} МБ");
        await Assert.That(card.Amount + card.Unit).IsEqualTo(expectedGb.HasValue ? $"{expectedGb:0.00} ГБ" : card.Value);
        await Assert.That(dashboard.Cards.Single(c => c.Title == "Общая память").Caption).IsEqualTo("Общая");
    }

    [Test]
    [Arguments(16, 354, 370, 4, 4)]
    [Arguments(12, 400, 300, 4, 3)]
    [Arguments(8, 250, 300, 2, 4)]
    public async Task ProcessorGridFits(int count, int width, int height, int columns, int rows)
    {
        await Assert.That(TraceGraph.Layout(count, width, height)).IsEqualTo((columns, rows));
    }

    [Test]
    public async Task GraphicsLayoutKeepsMissingValuesAndAdapterPreferences()
    {
        var store = new KeepShell.Testing.MemorySettings();
        var report = Report(Guid.NewGuid(), 1);
        var point = report.Samples[0] with
        {
            Devices = new([], [new("gpu", 0, 25, "Example", Engines: new Dictionary<string, double> { ["3D"] = 0 })])
        };
        report = report with { Samples = [point] };
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new(), store);
        dashboard.Display(report);
        dashboard.Selected = dashboard.Rows[^1];
        await Assert.That(dashboard.GraphicsPlots.Count).IsEqualTo(6);
        await Assert.That(dashboard.GraphicsPlots[0].Value).IsEqualTo($"{0:0.0} %");
        await Assert.That(dashboard.GraphicsPlots[1].Chart!.Values.Single()).IsNull();
        dashboard.SetGraphics(dashboard.GraphicsPlots[1].Mode, false);
        var restored = new DashboardViewModel(new ClipboardDouble(), new(), store);
        restored.Display(report);
        await Assert.That(restored.GraphicsPlots.Count).IsEqualTo(5);
        await Assert.That(restored.GraphicsPlots[1].Title).IsEqualTo("Кодирование");
    }

    [Test]
    public async Task MenuFromRemovedAdapterCannotChangeTheRemainingAdapter()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new(), new KeepShell.Testing.MemorySettings());
        var report = Report(Guid.NewGuid(), 1, 2);
        var first = new GraphicsActivity("a", 1, 5, "A");
        var second = new GraphicsActivity("b", 2, 6, "B");
        dashboard.Display(report with { Samples = [report.Samples[0] with { Devices = new([], [first, second]) }] });
        dashboard.Selected = dashboard.Rows[^1];
        var plot = dashboard.GraphicsPlots[0].Mode;
        var card = dashboard.Rows[^1].Fields.Cards.First();
        dashboard.Display(report with { Samples = [report.Samples[1] with { Devices = new([], [first]) }] });
        dashboard.Selected = dashboard.Rows[^1];
        dashboard.SetGraphics(plot, false);
        dashboard.SetCard(card, false);
        await Assert.That(dashboard.GraphicsPlots.Count).IsEqualTo(6);
        await Assert.That(dashboard.Cards.Any(c => c.Primary)).IsTrue();
        var current = dashboard.GraphicsPlots[0].Mode;
        dashboard.SetGraphics(current, false);
        dashboard.SetGraphics(current, false);
        await Assert.That(dashboard.GraphicsPlots.Count).IsEqualTo(5);
    }

    [Test]
    public async Task CachedProcessDetailsFollowTheLifetimeAndLatestActivity()
    {
        using var current = Process.GetCurrentProcess();
        var started = new DateTimeOffset(current.StartTime);
        var entry = new ProcessLiveEntry(current.Id, 0, current.ProcessName, "", false, 0, 0, 0, null, 0, 0, 0, 0, 0)
        { StartedAtUtc = started };
        var reader = new ProcessDetails();
        var initial = reader.Read([entry], false, null)[entry.Pid];
        var activity = new Dictionary<int, ProcessActivity> { [entry.Pid] = new(false, 0, 3) };
        var updated = reader.Read([entry], false, activity)[entry.Pid];
        await Assert.That(initial.ImageName).IsEqualTo(Path.GetFileName(Environment.ProcessPath));
        await Assert.That(ReferenceEquals(initial.ImageName, updated.ImageName)).IsTrue();
        await Assert.That(initial.Power).IsNull();
        await Assert.That(updated.Power).IsEqualTo(0d);
        await Assert.That(updated.Command).IsNull();
        var other = entry with { StartedAtUtc = started.AddSeconds(-1) };
        var reused = reader.Read([other], false, null)[entry.Pid];
        await Assert.That(reused.ImageName).IsNull();
        await Assert.That(reused.Power).IsNull();
    }

    [Test]
    public async Task ProcessPathRequiresTheOriginalProcess()
    {
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        var entry = new ProcessLiveEntry(current.Id, 0, current.ProcessName, "", false, 0, 0, 0, null, 0, 0, 0, 0, 0);
        await Assert.That(ProcessDetails.Location(entry).Path).IsNull();
        var started = new DateTimeOffset(current.StartTime);
        await Assert.That(ProcessDetails.Location(entry with { StartedAtUtc = started.AddSeconds(-1) }).Path).IsNull();
        await Assert.That(ProcessDetails.Location(entry with { StartedAtUtc = started }).Path).IsEqualTo(Environment.ProcessPath);
        await Assert.That(ProcessProfile.Read(entry with { StartedAtUtc = started }).Live).IsTrue();
        var reused = ProcessProfile.Read(entry with { StartedAtUtc = started.AddSeconds(-1) });
        await Assert.That(reused.Live).IsFalse();
        await Assert.That(reused.Children.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments(null, 0, "Нет данных за этот замер")]
    [Arguments(0d, 0, "Нет активности")]
    [Arguments(0.001, 1, "")]
    public async Task NetworkLeadersUseRawActivity(double? rate, int count, string message)
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var report = Report(Guid.NewGuid(), 1);
        var process = new ProcessLiveEntry(7, 0, "Test", "", false, 1, 2, 3, null, 1, 0, 0, 0, 0);
        var point = report.Samples[0] with
        {
            Devices = new([new("LAN", 0, 0, true)], []),
            TopNetwork = rate.HasValue ? [process with { NetworkBitsPerSec = rate }] : []
        };
        dashboard.Display(report with { Samples = [point] });
        dashboard.Selected = dashboard.Rows[^1];
        await Assert.That(dashboard.Leaders.Count).IsEqualTo(count);
        if (count == 0) await Assert.That(dashboard.EmptyLeaders).IsEqualTo(message);
    }

    [Test]
    public async Task HoverKeepsTheDisplayedLeaderUntilPointerLeaves()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var report = Report(Guid.NewGuid(), 1, 2);
        var entry = new ProcessLiveEntry(7, 0, "Test", "", false, 1, 2, 3, null, 1, 0, 0, 0, 0);
        var first = report.Samples[0] with { TopCpu = [entry with { CpuPct = 1 }] };
        var next = report.Samples[1] with { TopCpu = [] };
        dashboard.Display(report with { Samples = [first], LastSequence = first.Sequence });
        dashboard.HoldLeaders(true);
        dashboard.Display(report with { Samples = [first, next] });
        await Assert.That(dashboard.LastSequence).IsEqualTo(next.Sequence);
        await Assert.That(dashboard.Leaders.Single().Pid).IsEqualTo(7);
        await Assert.That(dashboard.LeaderTime).IsEqualTo(first.CapturedAtUtc);
        dashboard.HoldLeaders(false);
        await Assert.That(dashboard.Leaders.Count).IsEqualTo(0);
        await Assert.That(dashboard.LeaderTime).IsEqualTo(next.CapturedAtUtc);
    }

    [Test]
    public async Task WheelSkipsHiddenResourcesAndKeepsThePausedSample()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var report = Report(Guid.NewGuid(), 1, 2);
        var process = new ProcessLiveEntry(7, 0, "Test", "", false, 1, 2, 3, null, 1, 0, 0, 0, 0);
        dashboard.Display(report with
        {
            Samples = report.Samples.Select(p => p with
            {
                Devices = new([new("LAN", 0, 0, true)], []),
                TopNetwork = [process with { NetworkBitsPerSec = p.Sequence * 1000 }]
            }).ToArray()
        });
        dashboard.SetResource(dashboard.Rows[1], false);
        dashboard.Seek(0);
        dashboard.CycleResource(-1);
        await Assert.That(dashboard.Leaders.Single().Value).IsEqualTo($"{1:0.0} кбит/с");
        await Assert.That(dashboard.Paused).IsTrue();
        dashboard.CycleResource(1);
        await Assert.That(dashboard.Selected).IsEqualTo(dashboard.Rows[0]);
        await Assert.That(dashboard.Leaders.Count).IsEqualTo(0);
    }
}
