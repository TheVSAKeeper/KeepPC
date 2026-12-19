using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class ProcessHistoryTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ProcessMemorySurvivesChangesInPrecisionAndStorage(bool privateMemory)
    {
        var history = new ProcessHistory();
        var original = new ProcessLiveEntry(1, 0, "app", "", true, 0, 3.1, 4.2, 1, 1, 0, 0, 0, 0)
        { StartedAtUtc = DateTimeOffset.UnixEpoch };
        double[] values = [0.3, 10.25, 0, -0.0, int.MaxValue / 10d, double.MaxValue, 0.1, double.Epsilon];
        var frames = new List<ProcessBatch>();
        for (int i = 0; i < values.Length; i++)
        {
            var row = original with { Pid = 2, CpuPct = i / 3 };
            row = privateMemory ? row with { PrivateMemoryMb = values[i] } : row with { WorkingSetMb = values[i] };
            frames.Add(history.Pack([original, row]));
        }

        for (int i = 0; i < frames.Count; i++)
        {
            await Assert.That(frames[i][0].Restore()).IsEqualTo(original);
            var row = frames[i].ForPid(2).Single().Restore();
            double actual = privateMemory ? row.PrivateMemoryMb : row.WorkingSetMb;
            await Assert.That(BitConverter.DoubleToInt64Bits(actual)).IsEqualTo(BitConverter.DoubleToInt64Bits(values[i]));
        }
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(4)]
    public async Task ChangesInAllCountersKeepEarlierRowsAndPidSelection(int interval)
    {
        var history = new ProcessHistory();
        var frames = new List<(ProcessBatch Batch, ProcessLiveEntry[] Expected)>();
        for (int tick = 0; tick < 16; tick++)
        {
            int generation = tick / interval;
            var processes = Enumerable.Range(1, tick % 5 == 3 ? 9 : 10).Select(pid =>
                new ProcessLiveEntry(pid, 0, $"app-{pid}", "", true, generation + pid / 100d,
                    pid + tick / 10d, tick + pid / 10d, generation + 10, pid, generation, generation, 0, 0)
                {
                    StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(pid == 7 && tick >= 5 ? 2 : 1),
                    HasCpuRate = generation % 2 == 0,
                    HasReadRate = true,
                    HasWriteRate = generation % 3 != 1,
                    DiskBytesPerSec = pid == 4 ? tick : null
                }).ToArray();
            if (tick % 7 == 1) Array.Reverse(processes);
            frames.Add((history.Pack(processes), processes));
        }

        history.Clear();
        var after = history.Pack(frames[^1].Expected);
        await Assert.That(ReferenceEquals(after[0].Identity, frames[^1].Batch[0].Identity)).IsFalse();
        foreach (var (batch, expected) in frames)
        {
            await Assert.That(batch.Select(row => row.Restore()).SequenceEqual(expected)).IsTrue();
            await Assert.That(batch.ForPid(7).Single().Restore()).IsEqualTo(expected.Single(p => p.Pid == 7));
            await Assert.That(batch.ForPid(10).Count).IsEqualTo(expected.Length == 10 ? 1 : 0);
            await Assert.That(batch.ForPid(999)).IsEmpty();
        }
    }
}
