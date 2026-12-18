using KeepPC.Cli.Collectors;
using KeepPC.Cli.Formatting;
using KeepPC.Cli.Models;
using KeepPC.Core;

namespace KeepPC.Tests;

public sealed class SnapshotTests
{
    private static SnapshotReport Snapshot(params VolumeSummary[] volumes)
    {
        var cpu = new CpuSummary(1, 1, null, 8);
        var memory = new MemorySummary(32, 12, 20, 40, 12, null, null);
        return new(DateTimeOffset.UnixEpoch, 1, 1, cpu, memory, volumes, [], null, [], [], [], [],
            Diagnostics.EvaluateSnapshotAnomalies(cpu, memory, volumes, [], []));
    }

    [Test]
    [Arguments(7, 1, 1)]
    [Arguments(12, 1, 1)]
    [Arguments(16, 0, 2)]
    public async Task DiskIssueFollowsDriveAcrossChanges(int free, int changed, int resolved)
    {
        var before = Snapshot(new("C:", "", 100, 8, 8), new("D:", "", 100, 9, 9));
        var after = Snapshot(new("C:", "", 100, free, free), new("E:", "", 100, 8, 8));
        var diff = SystemCollector.ComputeDiff(before, after);
        await Assert.That(diff.ChangedAnomalies.Count).IsEqualTo(changed);
        await Assert.That(diff.ResolvedAnomalies.Count).IsEqualTo(resolved);
        await Assert.That(diff.NewAnomalies.Single()).Contains("E:");
        if (changed > 0) await Assert.That(ConsoleFormatter.FormatDiff(diff)).Contains("Changed anomalies:");
    }

    [Test]
    public async Task MissingWriteTotalDoesNotHideHighWriteRate()
    {
        var process = new ProcessLiveEntry(7, 0, "test", "", true, 0, 10, 20, 2, 1, 0, 30000, 0, null)
        { HasWriteRate = true };
        var snapshot = Snapshot() with { TopIo = [process] };
        await Assert.That(ConsoleFormatter.FormatSnapshot(snapshot)).Contains("TotW=n/a");
        var warnings = Diagnostics.EvaluateSnapshotAnomalies(snapshot.Cpu, snapshot.Memory, [], [], [process]);
        await Assert.That(warnings.Single().Summary).Contains("накоплено н/д");
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task MissingRatesRemainDistinctFromMeasuredZero(bool read, bool write)
    {
        var process = new ProcessLiveEntry(7, 0, "test", "", true, 0, 10, 20, 2, 1, 0, 90, 0, 55)
        { HasCpuRate = false, HasReadRate = read, HasWriteRate = write };
        var snapshot = Snapshot() with { TopCpu = [process], TopIo = [process] };
        var text = ConsoleFormatter.FormatSnapshot(snapshot);
        await Assert.That(text).Contains("CPU=n/a");
        await Assert.That(text).Contains(read ? "R=0KB/s" : "R=n/a");
        await Assert.That(text).Contains(write ? "W=90KB/s" : "W=n/a");
        await Assert.That(process.IoRate).IsNull();
        var warnings = Diagnostics.EvaluateSnapshotAnomalies(snapshot.Cpu, snapshot.Memory, [], [], [process]);
        await Assert.That(warnings.Single().Summary.Contains("н/д")).IsEqualTo(!write);
    }
}
