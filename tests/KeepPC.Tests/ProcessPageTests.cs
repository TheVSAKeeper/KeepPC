using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Tests;

public sealed class ProcessPageTests
{
    private static ProcessLiveEntry Entry(int pid, string name, bool known = true) =>
        new(pid, 0, name, "", false, pid, pid * 10, 0, 0, 0, pid, pid, 0, 0)
        { HasCpuRate = known, HasReadRate = known, HasWriteRate = known };

    private static HistoryPoint Point => new(1, DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(1),
        new(14, null, null, 8), new(32, 16, 16, 40, 15, null, null),
        [new("C", null, null, null, 15), new("D", null, null, null, 27)], 2, [], [], [], [])
    { Devices = new([new("Ethernet", 400, 600, true) { External = true }, new("Wi-Fi", 2000, 0, false) { External = true }], []) };

    [Test]
    [Arguments("Status")]
    [Arguments("Power")]
    [Arguments("Trend")]
    public async Task ActivityNoticeFollowsCollectorAndVisibleColumns(string key)
    {
        var page = new ProcessesViewModel { Active = true };
        var column = page.Columns.Single(c => c.Key == key);
        var entries = new[] { Entry(8, "Editor") };
        await page.DisplayLiveAsync(entries, Point, null);
        await Assert.That(page.ShowActivityNotice).IsFalse();
        column.Visible = true;
        await Assert.That(page.ShowActivityNotice).IsTrue();
        column.Visible = false;
        await Assert.That(page.ShowActivityNotice).IsFalse();
        column.Visible = true;
        await page.DisplayLiveAsync(entries, Point, new Dictionary<int, ProcessActivity>());
        await Assert.That(page.ShowActivityNotice).IsFalse();
        await page.DisplayLiveAsync(entries, Point, null);
        await Assert.That(page.ShowActivityNotice).IsTrue();
        page.Disconnect();
        await Assert.That(page.ShowActivityNotice).IsFalse();
    }

    [Test]
    public async Task SelectionFollowsTheInstanceAndPropertiesUseTheLatestSample()
    {
        var entry = Entry(8, "Editor") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var page = new ProcessesViewModel { Grouped = false };
        page.Display([entry], Point, new HashSet<int>());
        var row = page.SelectedRow = page.Rows.Single();
        var latest = Point with { CapturedAtUtc = Point.CapturedAtUtc.AddSeconds(1) };
        page.Display([entry with { TotalReadGb = 55 }], latest, new HashSet<int>());
        await Assert.That(ReferenceEquals(row, page.Rows.Single())).IsTrue();
        var live = page.SampleFor(row)!.Value;
        await Assert.That(live.Entry.TotalReadGb).IsEqualTo(55d);
        await Assert.That(live.Time).IsEqualTo(latest.CapturedAtUtc);
        await Assert.That(live.PreferOriginal).IsFalse();
        page.SetShiftPause(true);
        page.Display([entry], Point, new HashSet<int>());
        await Assert.That(page.SampleFor(row)).IsEqualTo((live.Entry, live.Time, true));
        page.SetShiftPause(false);
        page.Display([Entry(2, "Browser"), entry with { WorkingSetMb = 500 }], Point, new HashSet<int>());
        await Assert.That(page.SelectedRow!.Memory).IsEqualTo(500d);
        page.Display([entry with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(5) }], Point, new HashSet<int>());
        await Assert.That(page.SelectedRow).IsNull();
        await Assert.That(page.SampleFor(row)).IsNull();
    }

    [Test]
    public async Task ExpandedDocumentTitlesStayWithTheirProcessInstance()
    {
        var entry = Entry(8, "Editor") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var page = new ProcessesViewModel { Grouped = false };
        var titles = new Dictionary<int, WindowTarget[]> { [8] = [new(10, "Notes.txt"), new(11, "Notes.txt")] };
        page.Display([entry], Point, new HashSet<int> { 8 }, titles: titles);
        var row = page.Rows.Single();
        await Assert.That(page.EntryFor(row)).IsEqualTo(entry);
        await Assert.That(page.WindowsFor(row).Select(w => w.Handle).SequenceEqual(new nint[] { 10, 11 })).IsTrue();
        page.ExpandCommand.Execute(row.Group);
        await Assert.That(page.Rows.Single().Windows.Count).IsEqualTo(2);
        page.Display([entry with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(5) }], Point, new HashSet<int> { 8 }, titles: titles);
        await Assert.That(page.WindowsFor(row)).IsEmpty();
        await Assert.That(page.Rows.Single().Windows.Count).IsEqualTo(0);
    }

    [Test]
    public async Task PinsFollowLifetimeAcrossSortSearchAndReopening()
    {
        var settings = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(settings) { Grouped = false };
        var first = Entry(1, "app") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var second = Entry(2, "app") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        page.Display([first, second], Point, new HashSet<int>());
        var original = page.Rows[0];
        page.PinCommand.Execute(original);
        page.SortCommand.Execute("Cpu");
        await Assert.That(page.Rows[0].Pid).IsEqualTo("1");
        await Assert.That(page.Rows.Count).IsEqualTo(2);
        page.PinnedOnly = true;
        page = new ProcessesViewModel(settings);
        page.Display([second, first], Point, new HashSet<int>());
        await Assert.That(page.Rows.Single().Pinned).IsTrue();
        page.Search = "2";
        await Assert.That(page.Rows.Count).IsEqualTo(0);
        page.Search = "";
        page.Display([first with { StartedAtUtc = DateTimeOffset.UtcNow }], Point, new HashSet<int>());
        page.PinCommand.Execute(original);
        await Assert.That(page.Rows.Count).IsEqualTo(0);
        page.PinnedOnly = false;
        await Assert.That(page.Rows.Single().Pinned).IsFalse();
    }

    [Test]
    public async Task ComparisonKeepsOrderAndUsesOneSampleIncludingUnknownValues()
    {
        var store = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(store) { Grouped = false };
        var a = Entry(1, "app") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var b = Entry(2, "app", false) with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        page.Display([a, b], Point, new HashSet<int>());
        page.MarkCommand.Execute(page.Rows[1]);
        page.MarkCommand.Execute(page.Rows[0]);
        page.Comparing = true;
        page = new ProcessesViewModel(store) { Comparing = true };
        page.Display([b, a], Point, new HashSet<int>());
        page.Search = "1";
        var column = page.Comparison.Columns[0];
        await Assert.That(page.Comparison.Columns[0].Pid).IsEqualTo(2);
        await Assert.That(column.Sample).IsEqualTo((b, Point.CapturedAtUtc, false));
        await Assert.That(page.Comparison.Columns[0].Stats.Values[0].Text).IsEqualTo("–");
        await Assert.That(page.Comparison.Columns[1].Stats.Values[0].Highest).IsFalse();
        await Assert.That(page.Comparison.Columns[0].Stats.Values[1].Highest).IsTrue();
        page.PauseCommand.Execute(null);
        page.Display([a], Point, new HashSet<int>());
        await Assert.That(page.Comparing).IsTrue();
        await Assert.That(column.Sample).IsEqualTo((b, Point.CapturedAtUtc, true));
        page.PauseCommand.Execute(null);
        var later = Point with { Sequence = 2, CapturedAtUtc = Point.CapturedAtUtc.AddSeconds(1) };
        page.Display([a with { WorkingSetMb = 100 }, b], later, new HashSet<int>());
        await Assert.That(column.Sample).IsEqualTo((b, later.CapturedAtUtc, false));
        await Assert.That(page.Comparison.Columns[1].Stats.Values[1].Highest).IsTrue();
        page.Display([a, b with { StartedAtUtc = DateTimeOffset.UtcNow }], Point, new HashSet<int>());
        await Assert.That(page.Comparison.Columns.Count).IsEqualTo(0);
        page.Comparing = false;
        await Assert.That(page.Rows.Single().Compared).IsTrue();
        page.ClearComparisonCommand.Execute(null);
        await Assert.That(page.HasComparison).IsFalse();
    }

    [Test]
    public async Task MissingComparisonMembersCanBeReplacedAndRemovedWithoutLosingTheBaseline()
    {
        var store = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(store) { Grouped = false };
        var first = Entry(1, "First") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var second = first with { Pid = 2, Name = "Second" };
        var third = first with { Pid = 3, Name = "Third" };
        var replacement = first with { Pid = 4, Name = "Replacement" };
        page.Display([first, second, third], Point, new HashSet<int>());
        foreach (var row in page.Rows.ToArray()) page.MarkCommand.Execute(row);
        page.Comparing = true;
        page.Comparison.UseBaselineCommand.Execute(2);
        page.Display([first, replacement], Point, new HashSet<int>());
        var editor = page.Editor;
        await Assert.That(editor.Expanded).IsTrue();
        editor.BeginCommand.Execute(editor.Members[1]);
        editor.Search = "4";
        var choice = editor.Candidates.Single();
        page.Display([first], Point, new HashSet<int>());
        editor.ReplaceCommand.Execute(choice);
        await Assert.That(page.CanCompare).IsFalse();
        page.Display([first, replacement], Point, new HashSet<int>());
        editor.ReplaceCommand.Execute(choice);
        editor.RemoveCommand.Execute(editor.Members[2]);
        var restored = new ProcessesViewModel(store) { Comparing = true };
        restored.Display([first, replacement, third], Point, new HashSet<int>());
        await Assert.That(restored.Editor.Members.Length).IsEqualTo(2);
        await Assert.That(restored.Comparison.Columns[1].Pid).IsEqualTo(4);
        await Assert.That(restored.Comparison.Reference!.Pid).IsEqualTo(4);
    }

    [Test]
    public async Task RestartedComparisonWaitsForNamesAndKeepsOrderAndReference()
    {
        var store = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(store) { Grouped = false };
        var a = Entry(1, "app") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var b = Entry(2, "Тест, 100%") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        page.Display([a, b], Point, new HashSet<int>());
        page.MarkCommand.Execute(page.Rows.Single(r => r.Pid == "1"));
        page.MarkCommand.Execute(page.Rows.Single(r => r.Pid == "2"));
        page.Comparing = true;
        page.Comparison.UseBaselineCommand.Execute(2);
        page = new ProcessesViewModel(store) { Comparing = true };
        var other = b with { Name = "other", StartedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1) };
        page.Display([other], Point, new HashSet<int>());
        await Assert.That(page.CanCompare).IsFalse();
        await Assert.That(page.Status).Contains("Тест, 100%");
        page = new ProcessesViewModel(store) { Comparing = true };
        var next = b with { Pid = 4, Name = "тест, 100%", StartedAtUtc = other.StartedAtUtc };
        page.Display([next, other, a with { Pid = 3 }], Point, new HashSet<int>());
        await Assert.That(page.Comparison.Columns[0].Pid).IsEqualTo(3);
        await Assert.That(page.Comparison.Reference!.Pid).IsEqualTo(4);
        page.Display([], Point, new HashSet<int>());
        page.ClearComparisonCommand.Execute(null);
        page = new ProcessesViewModel(store);
        page.Display([a, b], Point, new HashSet<int>());
        await Assert.That(page.HasComparison).IsFalse();
    }

    [Test]
    public async Task OldComparisonLearnsNamesAndAmbiguousRestartsNeedManualChoice()
    {
        var store = new KeepShell.Testing.MemorySettings();
        var a = Entry(1, "app") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        store.SetValue("wpf.processes.compare", $"1:{DateTimeOffset.UnixEpoch.UtcTicks}");
        var page = new ProcessesViewModel(store);
        page.Display([a], Point, new HashSet<int>());
        page = new ProcessesViewModel(store) { Grouped = false };
        var b = a with { Pid = 2 };
        var c = a with { Pid = 3 };
        page.Display([b, c], Point, new HashSet<int>());
        await Assert.That(page.Rows.Any(r => r.Compared)).IsFalse();
        page.MarkCommand.Execute(page.Rows.Single(r => r.Pid == "3"));
        page = new ProcessesViewModel(store) { Grouped = false };
        page.Display([b, c], Point, new HashSet<int>());
        await Assert.That(page.Rows.Single(r => r.Compared).Pid).IsEqualTo("3");
        page.Display([b], Point, new HashSet<int>());
        await Assert.That(page.Rows.Single().Compared).IsTrue();
        await Assert.That(page.CanCompare).IsFalse();
    }

    [Test]
    public async Task ComparisonPairsSamplesChangesBaselineAndExpiresOldPeaks()
    {
        var settings = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(settings) { Grouped = false };
        var first = Entry(10, "a") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var second = Entry(20, "b") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        void Sample(int secondNumber, double? cpu) => page.Display(
            [first, second with { CpuPct = cpu ?? 0, HasCpuRate = cpu.HasValue }],
            Point with { Sequence = secondNumber + 1, CapturedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(secondNumber) },
            new HashSet<int>());
        Sample(0, 40);
        page.MarkCommand.Execute(page.Rows[0]);
        page.MarkCommand.Execute(page.Rows[1]);
        page.Comparing = true;
        Sample(1, null);
        Sample(3, 5);
        var comparison = page.Comparison;
        var a = comparison.Columns[0];
        var b = comparison.Columns[1];
        await Assert.That(b.Stats.Above).IsEqualTo("1 из 2");
        await Assert.That(b.Stats.Change).IsEqualTo($"−{35:0.0} п. п.");
        await Assert.That(b.Stats.Chart.Values.Count).IsEqualTo(4);
        await Assert.That(b.Stats.Chart.Values[2]).IsNull();
        await Assert.That(a.Stats.Chart.Maximum).IsEqualTo(100d);
        comparison.UseBaselineCommand.Execute(20);
        await Assert.That(a.Stats.Values[0].Difference).IsEqualTo($"+{5:0.0} п. п.");
        await Assert.That(b.Stats.Baseline).IsTrue();
        Sample(61, 0);
        await Assert.That(a.Stats.Chart.Maximum).IsEqualTo(100d);
        await Assert.That(a.Stats.Above).IsEqualTo("2 из 2");
        await Assert.That(b.Stats.Change).IsEqualTo("–");
        comparison.MetricIndex = 1;
        await Assert.That(b.Stats.Chart.Maximum).IsEqualTo(Point.Memory.TotalGb * 1024);
        page = new ProcessesViewModel(settings) { Comparing = true };
        Sample(62, 1);
        await Assert.That(page.Comparison.MetricIndex).IsEqualTo(1);
        await Assert.That(page.Comparison.Columns[1].Stats.Baseline).IsTrue();
        await Assert.That(page.Comparison.Columns[1].Stats.Chart.Values.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ComparisonUsesProcessIconsAndRestoresSingleLineDisplay()
    {
        var store = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(store) { Grouped = false };
        var first = Entry(10, "a") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var second = Entry(20, "b") with { StartedAtUtc = DateTimeOffset.UnixEpoch };
        var icon = new System.Windows.Media.DrawingImage();
        icon.Freeze();
        var details = new Dictionary<int, ProcessDetail>
        {
            [10] = new(icon, null, null, null, false, null, null)
        };
        page.Display([first, second], Point, new HashSet<int>(), details);
        page.MarkCommand.Execute(page.Rows[0]);
        page.MarkCommand.Execute(page.Rows[1]);
        page.Comparing = true;
        var view = page.Comparison;
        await Assert.That(ReferenceEquals(view.Columns[0].Icon, icon)).IsTrue();
        await Assert.That(view.Columns[1].Icon).IsNull();
        await Assert.That(view.Reference?.Pid).IsEqualTo(10);
        view.Reference = view.Columns[1];
        var options = view.Options;
        options.Differences = options.Compact = true;
        options.Rows[1].Visible = options.Graphs = options.Statistics = options.Bars = options.Highlight = false;
        options.Seconds = 15;
        page.Display([first, second], Point with { Sequence = 2, CapturedAtUtc = Point.CapturedAtUtc.AddSeconds(16) }, new HashSet<int>());
        await Assert.That(view.Columns[0].Stats.Chart.Values.Count).IsEqualTo(1);
        var restored = new ProcessesViewModel(store) { Comparing = true };
        restored.Display([second, first], Point, new HashSet<int>(), details);
        view = restored.Comparison;
        await Assert.That(view.Reference?.Pid).IsEqualTo(20);
        await Assert.That(view.VisibleMetrics.Count).IsEqualTo(7);
        await Assert.That(view.Options.Seconds).IsEqualTo(15);
        await Assert.That(view.Options.ShowTrend).IsFalse();
        await Assert.That(view.Options.Compact).IsTrue();
        await Assert.That(view.Columns[0].Stats.Values[0].Display).IsEqualTo($"−{10:0.0} п. п.");
        await Assert.That(view.Columns[1].Stats.Values[0].Display).IsEqualTo($"{20:0.0} %");
        view.Options.ResetCommand.Execute(null);
        await Assert.That(view.VisibleMetrics.Count).IsEqualTo(8);
        await Assert.That(view.Columns[0].Stats.Values[0].Display).IsEqualTo($"{10:0.0} %");
        await Assert.That(view.Options.ShowTrend).IsTrue();
    }

    [Test]
    public async Task LayoutAndHandleSortSurviveDiskRoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.toml");
        try
        {
            using (var settings = new KeepShell.Bootstrap.SettingsStore(path))
            {
                var page = new ProcessesViewModel(settings) { NameWidth = 135 };
                var handles = page.Columns.Single(c => c.Key == "Handles");
                handles.Visible = true;
                handles.Width = 87;
                page.Move(handles, page.VisibleColumns[0]);
                page.SortCommand.Execute("Handles");
            }
            using var reopened = new KeepShell.Bootstrap.SettingsStore(path);
            var view = new ProcessesViewModel(reopened);
            await Assert.That(view.NameWidth).IsEqualTo(135);
            await Assert.That(view.VisibleColumns[0].Key).IsEqualTo("Handles");
            await Assert.That(view.VisibleColumns[0].Width).IsEqualTo(87);
            await Assert.That(view.Grouped).IsFalse();
            var app = Entry(1, "app") with { StartedAtUtc = DateTimeOffset.UnixEpoch, Handles = 9 };
            view.Display([app, Entry(2, "app") with { Handles = 100 }, Entry(3, "other") with { Handles = null }],
                Point, new HashSet<int> { 1, 2, 3 });
            await Assert.That(view.Rows[0].Pid).IsEqualTo("2");
            await Assert.That(view.Rows[0].CanClose).IsFalse();
            await Assert.That(view.Rows[1].CanClose).IsTrue();
            await Assert.That(view.Rows[2].Cells[0].Text).IsEqualTo("–");
            view.Grouped = true;
            await Assert.That(view.Rows[1].Cells[0].Text).IsEqualTo("109");
            await Assert.That(view.Rows[1].CanClose).IsFalse();
            view.ResetColumns();
            var reset = new ProcessesViewModel(reopened);
            await Assert.That(reset.NameWidth).IsEqualTo(0);
            await Assert.That(reset.VisibleColumns[0].Key).IsEqualTo("Pid");
            await Assert.That(reset.NameDirection).IsNotNull();
        }
        finally { File.Delete(path); }
    }

    [Test]
    [Arguments(0d, 0d, "Б/с")]
    [Arguments(512d, 512d, "Б/с")]
    [Arguments(1024d, 1d, "КБ/с")]
    [Arguments(1048576d, 1d, "МБ/с")]
    [Arguments(1073741824d, 1d, "ГБ/с")]
    public async Task RatesChooseUnits(double value, double amount, string unit) =>
        await Assert.That(ProcessRate.Bytes(value)).IsEqualTo($"{amount:0.0} {unit}");

    [Test]
    public async Task ColumnSelectionSurvivesReopeningAndUsesNumericSort()
    {
        var settings = new KeepShell.Testing.MemorySettings();
        var page = new ProcessesViewModel(settings);
        var disk = page.Columns.Single(c => c.Key == "Disk");
        disk.Visible = true;
        disk.Percent = true;
        page.Columns.Single(c => c.Key == "Io").Visible = false;
        page = new ProcessesViewModel(settings);
        await Assert.That(page.VisibleColumns.Any(c => c.Key == "Io")).IsFalse();
        await Assert.That(page.VisibleColumns.Single(c => c.Key == "Disk").Percent).IsTrue();
        page.Display([Entry(1, "a") with { DiskBytesPerSec = 1024 }, Entry(2, "b") with { DiskBytesPerSec = 3072 }],
            Point, new HashSet<int>());
        page.SortCommand.Execute("Disk");
        await Assert.That(page.Rows[0].Pid).IsEqualTo("2");
        await Assert.That(page.Rows[0].Cells.Single(c => c.Key == "Disk").Text).IsEqualTo($"{75:0.0}%");
        page.Columns.Single(c => c.Key == "Disk").Visible = false;
        await Assert.That(page.NameDirection).IsNotNull();
    }

    [Test]
    public async Task DeviceColumnsUseTheSampleEvenWithoutWindowsMetadata()
    {
        var page = new ProcessesViewModel();
        foreach (var column in page.Columns.Where(c => c.Key is "Disk" or "Network"))
        {
            column.Visible = true;
            column.Percent = false;
        }
        var first = Entry(1, "app") with { DiskBytesPerSec = 1024, NetworkBitsPerSec = 0 };
        var second = Entry(2, "app") with { DiskBytesPerSec = 2048 };
        string? Value(string key) => page.Rows.Single(r => !r.Heading).Cells.Single(c => c.Key == key).Text;
        page.Display([first], Point, new HashSet<int>());
        await Assert.That(Value("Network")).IsEqualTo($"{0:0.0} бит/с");
        page.Display([first, second], Point, new HashSet<int>());
        await Assert.That(Value("Disk")).IsEqualTo($"{3:0.0} КБ/с");
        await Assert.That(Value("Network")).IsEqualTo(Metric.Number(null));
    }

    [Test]
    public async Task HeaderUsesWholeSampleAndPausesWithRows()
    {
        var page = new ProcessesViewModel();
        page.Display([Entry(1, "a"), Entry(2, "b")], Point, new HashSet<int>());
        page.Search = "a";
        page.PauseCommand.Execute(null);
        page.Display([], Point with { Cpu = new(80, null, null, 8) }, new HashSet<int>());
        await Assert.That(page.Totals.Cpu).IsEqualTo($"{14:0.0}%");
        await Assert.That(page.Totals.Memory).IsEqualTo($"{50:0.0}%");
        await Assert.That(page.Totals.Io).IsEqualTo($"{6:0.0} КБ/с");
        await Assert.That(page.Totals.Devices).IsEqualTo($"Диск {27:0.0}%    Сеть {1:0.0} кбит/с");
    }

    [Test]
    [Arguments("Pid")]
    [Arguments("Cpu")]
    [Arguments("Memory")]
    [Arguments("Io")]
    public async Task SortingRestoresGroupingForNameOnly(string column)
    {
        var page = new ProcessesViewModel();
        page.Display([Entry(1, "app"), Entry(2, "app")], Point, new HashSet<int>());
        foreach (var key in new[] { column, column, "Name", "Name" })
        {
            page.Grouped = key != "Name";
            page.SortCommand.Execute(key);
            await Assert.That(page.Grouped).IsEqualTo(key == "Name");
            await Assert.That(page.Rows.Count(row => !row.Heading)).IsEqualTo(key == "Name" ? 1 : 2);
        }
    }

    [Test]
    public async Task BarsCompareWithVisibleMaximumAndIgnoreUnknownRates()
    {
        var page = new ProcessesViewModel { Grouped = false };
        page.Display([Entry(1, "a"), Entry(2, "b"), Entry(3, "c", false)], Point, new HashSet<int>());
        await Assert.That(page.Rows[0].CpuBar).IsEqualTo(0.5);
        await Assert.That(page.Rows[2].IoBar).IsEqualTo(0d);
        await Assert.That(page.Rows[2].MemoryBar).IsEqualTo(1d);
        page.Search = "a";
        await Assert.That(page.Rows.Single().CpuBar).IsEqualTo(1d);
    }

    [Test]
    public async Task GroupIncludesWorkersAndExpandsWithoutLosingPid()
    {
        var page = new ProcessesViewModel();
        page.Display([Entry(1, "app"), Entry(2, "APP"), Entry(3, "service")], Point, new HashSet<int> { 1 });
        await Assert.That(page.Rows[0].Name).IsEqualTo("Приложения (1)");
        await Assert.That(page.Rows[1].Memory).IsEqualTo(30d);
        await Assert.That(page.Rows[1].Io).IsEqualTo(6d);
        await Assert.That(page.Rows[1].Expanded).IsFalse();
        page.ExpandCommand.Execute("app");
        await Assert.That(page.Rows[1].Expanded).IsTrue();
        await Assert.That(page.Rows[3].Pid).IsEqualTo("2");
        await Assert.That(page.Rows[2].ExpandLabel).IsNull();
        await Assert.That(page.Rows[4].Name).IsEqualTo("Фоновые процессы (1)");
        page.Search = "2";
        await Assert.That(page.Rows.Single(r => !r.Heading).Pid).IsEqualTo("2");
    }

    [Test]
    [Arguments("Cpu")]
    [Arguments("Io")]
    public async Task MissingRatesSortLastAndPauseFreezesSnapshot(string key)
    {
        var page = new ProcessesViewModel { Grouped = false };
        page.Display([Entry(1, "a"), Entry(2, "a"), Entry(3, "b", false)], Point, new HashSet<int>());
        page.SortCommand.Execute(key);
        var column = page.Columns.Single(c => c.Key == key);
        await Assert.That(column.Direction).IsEqualTo(System.ComponentModel.ListSortDirection.Descending);
        await Assert.That(page.NameDirection).IsNull();
        await Assert.That(page.Rows[0].Pid).IsEqualTo("2");
        page.PauseCommand.Execute(null);
        page.Display([], Point, new HashSet<int>());
        page.SortCommand.Execute(key);
        await Assert.That(column.Direction).IsEqualTo(System.ComponentModel.ListSortDirection.Ascending);
        await Assert.That(page.Rows[0].Pid).IsEqualTo("1");
        await Assert.That(page.Rows[2].CpuText).IsEqualTo("–");
        page.PauseCommand.Execute(null);
        page.Display([], Point, new HashSet<int>());
        await Assert.That(page.Rows.Count).IsEqualTo(0);
    }
}
