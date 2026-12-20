using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Tests.HistoryTests;

namespace KeepPC.Tests;

public sealed class ProcessFamilyTests
{
    private static ProcessLiveEntry Entry(int pid, int parent, string name, string launcher, int started) =>
        Sample(5, pid).Processes[0] with
        {
            ParentPid = parent,
            ParentName = launcher,
            ParentAlive = true,
            Name = name,
            StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(started)
        };

    [Test]
    public async Task HistoryFollowsVerifiedLifetimesAfterParentExit()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), null, new Clock());
        var root = Entry(10, 0, "Shell", "", 0);
        var parent = Entry(20, 10, "PowerShell", "Shell", 1);
        var child = Entry(30, 20, "dotnet", "PowerShell", 2);
        history.Append(Sample(0, 0) with { Processes = [root, parent, child] });
        var ended = child with { ParentAlive = false, ParentName = "<DEAD:20>" };
        ProcessLiveEntry[] snapshot =
        [
            ended, Entry(20, 10, "Editor", "Shell", 3), Entry(40, 30, "Worker", "dotnet", 3),
            Entry(50, 30, "Earlier", "dotnet", 1)
        ];
        history.Append(Sample(0, 0) with { Processes = snapshot });
        var report = history.ReadProcesses(new(ProcessMetric.Cpu), CancellationToken.None)!;
        var family = ProcessFamily.From(ended, snapshot, report);
        await Assert.That(family.ParentName).IsEqualTo("PowerShell");
        await Assert.That(family.Parents.Length).IsEqualTo(2);
        await Assert.That(family.Parents[0]).Contains("Shell  ·  PID 10");
        await Assert.That(family.Parents[1]).Contains("PowerShell  ·  PID 20");
        await Assert.That(family.Children.Single()).Contains("Worker");
        await Assert.That(family.Parents.Any(p => p.Contains("Editor", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments(9, "PowerShell", true)]
    [Arguments(1, "Other", true)]
    [Arguments(1, "PowerShell", false)]
    [Arguments(-1, "PowerShell", true)]
    public async Task UnconfirmedParentCannotAppearInHistoricalTree(int started, string name, bool alive)
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), null, new Clock());
        var child = Entry(30, 20, "dotnet", "PowerShell", 2) with { ParentAlive = alive };
        var parent = Entry(20, 10, name, "Shell", started);
        if (started < 0) parent = parent with { StartedAtUtc = null };
        history.Append(Sample(0, 0) with { Processes = [parent, child] });
        var report = history.ReadProcesses(new(ProcessMetric.Cpu), CancellationToken.None)!;
        await Assert.That(ProcessFamily.From(child, [parent, child], report).Parents.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ProcessRowReplacesParentWhenItIsNoLongerPresent()
    {
        var page = new ProcessesViewModel();
        var entry = Entry(30, 20, "dotnet", "PowerShell", 2);
        var point = ShellTests.Report(Guid.NewGuid(), 1).Samples.Single();
        page.Display([entry], point, new HashSet<int>());
        await Assert.That(page.Rows.Single(row => row.Pid == "30").Origin).IsEqualTo("От PowerShell");
        page.Display([entry with { ParentAlive = false, ParentName = "<DEAD:20>" }], point, new HashSet<int>());
        var row = page.Rows.Single(item => item.Pid == "30");
        await Assert.That(row.Origin).IsEqualTo("Родитель · PID 20");
        await Assert.That(row.Hint).DoesNotContain("DEAD");
    }
}
