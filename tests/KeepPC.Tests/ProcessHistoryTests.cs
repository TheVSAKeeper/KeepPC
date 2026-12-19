using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class ProcessHistoryTests
{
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
