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
