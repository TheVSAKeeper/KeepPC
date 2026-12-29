using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Tests;

public sealed class ProcessRefreshTests
{
    private static HistoryPoint Point => ShellTests.Report(Guid.NewGuid(), 1).Samples.Single();

    private static ProcessLiveEntry Entry(int pid, string name) =>
        new(pid, 0, name, "", false, pid, 10 * pid, 0, 0, 0, pid, pid, 0, 0)
        { StartedAtUtc = DateTimeOffset.UnixEpoch, HasCpuRate = true, HasReadRate = true, HasWriteRate = true };

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ChangesOnlyNotifyTheAffectedCells(bool grouped)
    {
        var page = new ProcessesViewModel { Grouped = grouped };
        var first = Entry(1, "A");
        var second = Entry(2, "B");
        var windows = new HashSet<int>();
        page.Display([first, second], Point, windows);
        var row = page.SelectedRow = page.Rows.Single(r => r.Pid == "1");
        var cpu = row.Cells.Single(c => c.Key == "Cpu");
        var changes = new List<string>();
        foreach (var cell in row.Cells)
            cell.PropertyChanged += (_, e) => changes.Add($"{cell.Key}.{e.PropertyName}");
        int replacements = 0;
        page.Rows.CollectionChanged += (_, _) => replacements++;

        page.Display([first, second], Point, windows);
        await Assert.That(changes).IsEmpty();
        page.Display([first, second with { CpuPct = 4 }], Point, windows);
        await Assert.That(changes.Single()).IsEqualTo("Cpu.Bar");
        await Assert.That(cpu.Bar).IsEqualTo(0.25);
        changes.Clear();
        page.Display([first with { HasCpuRate = false }, second], Point, windows);
        await Assert.That(changes.Order().SequenceEqual(["Cpu.Bar", "Cpu.Text"])).IsTrue();
        await Assert.That(cpu.Text).IsEqualTo("–");
        await Assert.That(cpu.Bar).IsEqualTo(0d);
        await Assert.That(row.Cpu).IsNull();
        await Assert.That(replacements).IsEqualTo(0);
        await Assert.That(ReferenceEquals(page.SelectedRow, row)).IsTrue();
        await Assert.That(row.Members).IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StartingAndExitingProcessesKeepUnaffectedRowsAndSelection(bool grouped)
    {
        var page = new ProcessesViewModel { Grouped = grouped };
        var windows = new HashSet<int>();
        var first = Entry(1, "B");
        var second = Entry(2, "D");
        page.Display([first, second], Point, windows);
        var original = page.Rows.Where(r => !r.Heading).ToArray();
        page.SelectedRow = original[1];
        int updates = 0;
        page.Rows.CollectionChanged += (_, e) =>
        {
            if (e.OldItems?.Cast<ProcessRow>().Any(original.Contains) == true) updates++;
        };
        page.Display([Entry(3, "A"), first, Entry(4, "C"), second], Point, windows);
        await Assert.That(page.Rows.Where(r => !r.Heading).Select(r => r.Name).SequenceEqual(["A", "B", "C", "D"])).IsTrue();
        await Assert.That(ReferenceEquals(page.SelectedRow, original[1])).IsTrue();
        page.Display([first, second], Point, windows);
        await Assert.That(page.Rows.Where(r => !r.Heading).SequenceEqual(original)).IsTrue();
        await Assert.That(updates).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IoHeaderIncludesKnownRatesWhileIncompleteGroupsStayUnknown(bool grouped)
    {
        var page = new ProcessesViewModel { Grouped = grouped };
        var unknown = Entry(1, "app") with { HasWriteRate = false };
        var known = Entry(2, "app");
        var windows = new HashSet<int>();
        page.Display([unknown], Point, windows);
        await Assert.That(page.Totals.Io).IsEqualTo("–");
        page.Display([unknown, known], Point, windows);
        await Assert.That(page.Totals.Io).IsEqualTo($"{4:0.0} КБ/с");
        await Assert.That(page.Rows.First(r => !r.Heading).Io).IsNull();
        page.Display([known with { ReadKbPerSec = 0, WriteKbPerSec = 0 }], Point, windows);
        await Assert.That(page.Totals.Io).IsEqualTo($"{0:0.0} Б/с");
        await Assert.That(page.Rows.Single(r => !r.Heading).Io).IsEqualTo(0d);
    }

    [Test]
    [Arguments("Cpu")]
    [Arguments("Memory")]
    [Arguments("Disk")]
    [Arguments("Io")]
    public async Task EqualSortKeysUsePidInBothDirections(string column)
    {
        var page = new ProcessesViewModel();
        page.Columns.Single(c => c.Key == column).Visible = true;
        var first = Entry(1, "same") with { DiskBytesPerSec = 6 };
        page.Display([first with { Pid = 3 }, first, first with { Pid = 2 }], Point, new HashSet<int>());
        for (int i = 0; i < 2; i++)
        {
            page.SortCommand.Execute(column);
            await Assert.That(page.Rows.Select(r => r.Pid).SequenceEqual(["1", "2", "3"])).IsTrue();
        }
    }

    [Test]
    [Arguments("Cpu")]
    [Arguments("Memory")]
    public async Task ReorderedProcessesKeepCellBindingsAndCommandTargets(string column)
    {
        var page = new ProcessesViewModel();
        var windows = new HashSet<int>();
        var first = Entry(1, "A");
        var second = Entry(2, "B");
        page.Display([first, second], Point, windows);
        page.SortCommand.Execute(column);
        var original = page.SelectedRow = page.Rows[0];
        var cells = original.Cells;
        await Assert.That(original.Pid).IsEqualTo("2");

        page.Display([first with { CpuPct = 3, WorkingSetMb = 40 }, second], Point, windows);
        var current = page.Rows[0];
        await Assert.That(current.Pid).IsEqualTo("1");
        await Assert.That(ReferenceEquals(current.Cells, cells)).IsTrue();
        await Assert.That(cells.Single(c => c.Key == "Pid").Text).IsEqualTo("1");
        await Assert.That(cells.Single(c => c.Key == column).Bar).IsEqualTo(1d);
        await Assert.That(page.Rows[1].Cells.Single(c => c.Key == column).Bar).IsEqualTo(column == "Cpu" ? 2d / 3 : 0.5);
        await Assert.That(ReferenceEquals(page.SelectedRow, page.Rows[1])).IsTrue();
        await Assert.That(original.Cells).IsEmpty();
        await Assert.That(page.EntryFor(original)).IsEqualTo(second);

        page.PinCommand.Execute(original);
        await Assert.That(page.Rows.Single(r => r.Pinned).Pid).IsEqualTo("2");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task MissingWindowRejectsBothActionsEvenForTheCurrentProcess(bool maximize)
    {
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        var entry = Entry(current.Id, "App") with { StartedAtUtc = new DateTimeOffset(current.StartTime).ToUniversalTime() };
        var error = WindowOwners.Activate(entry, new(0, "Missing"), maximize);
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task ReorderedColumnsAndWindowTitlesStayWithTheirInstance()
    {
        var page = new ProcessesViewModel { Grouped = false };
        var process = Entry(1, "App");
        var owners = new HashSet<int> { 1 };
        void Show(string title, int handle = 1) => page.Display([process], Point, owners,
            titles: new Dictionary<int, WindowTarget[]> { [1] = [new(handle, title)] });
        Show("First");
        page.ExpandCommand.Execute(page.Rows.Single().Group);
        var row = page.SelectedRow = page.Rows.Single();
        Show("First");
        await Assert.That(ReferenceEquals(page.Rows.Single(), row)).IsTrue();
        Show("Second");
        await Assert.That(page.SelectedRow!.Windows.Single().Title).IsEqualTo("Second");
        Show("Second", 2);
        await Assert.That(page.SelectedRow!.Windows.Single().Handle).IsEqualTo((nint)2);
        var memory = page.VisibleColumns.Single(c => c.Key == "Memory");
        page.Move(memory, page.VisibleColumns[0]);
        await Assert.That(page.SelectedRow!.Cells[0].Key).IsEqualTo("Memory");
        await Assert.That(page.SelectedRow.Cells[0].Text).IsEqualTo($"{10:N1}");
        memory.Percent = true;
        await Assert.That(page.SelectedRow.Cells[0].Text).IsEqualTo($"{1000d / (32 * 1024):0.0}%");
        process = process with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(1) };
        Show("Third");
        await Assert.That(page.SelectedRow).IsNull();
        await Assert.That(page.Rows.Single().Windows).IsEmpty();
    }
}
