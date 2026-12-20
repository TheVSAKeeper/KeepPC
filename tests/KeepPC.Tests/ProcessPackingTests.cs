using KeepPC.Core;
using KeepPC.Monitor;
using static KeepPC.Tests.HistoryTests;

namespace KeepPC.Tests;

public sealed class ProcessPackingTests
{
    [Test]
    [Arguments(null, true, false)]
    [Arguments(true, true, true)]
    [Arguments(false, false, null)]
    public async Task PackedMeasurementsRoundTripWithoutLosingAvailability(bool? cpu, bool? read, bool? write)
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), clock);
        var sample = Sample(2, 1);
        var process = new ProcessLiveEntry(42, 17, "Editor", "Launcher", true, 12.345, 234.5, 3456.7,
            cpu == true ? 0 : null, 3, 0, 12345.6, read == true ? 0 : null, write == true ? null : 51.2)
        {
            StartedAtUtc = DateTimeOffset.UnixEpoch.AddTicks(123),
            Gpu = new(65, "Copy") { Adapters = new() { ["card"] = 65 } },
            DiskBytesPerSec = read == true ? null : 0,
            NetworkBitsPerSec = write == true ? 123.456 : null,
            HasCpuRate = cpu,
            HasReadRate = read,
            HasWriteRate = write
        };
        history.Append(sample with { Processes = [process], Devices = new([], [new("card", 70, null)]) });
        clock.Seconds++;
        history.Append(sample);
        var point = history.Read(new(0, 1, 0)).Samples[0];
        await Assert.That(point.TopMemory.Single()).IsEqualTo(process);
        await Assert.That(point.TopCpu.Count).IsEqualTo(cpu == true ? 1 : 0);
        await Assert.That(point.TopIo.Count).IsEqualTo(process.IoRate.HasValue ? 1 : 0);
        await Assert.That(point.TopDisk.Count).IsEqualTo(process.DiskBytesPerSec.HasValue ? 1 : 0);
        await Assert.That(point.TopNetwork.Count).IsEqualTo(process.NetworkBitsPerSec.HasValue ? 1 : 0);
        await Assert.That(point.TopGraphics["card"].Single()).IsEqualTo(process);
        var expected = Diagnostics.EvaluateSnapshotAnomalies(sample.Cpu, sample.Memory, [], [], [process]);
        await Assert.That(point.Anomalies.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task HistoryDistinguishesIdleGpuFromMissingMeasurements()
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), clock);
        var sample = Sample(2, 1);
        var idle = sample.Processes.Single() with { Gpu = new(0, "Copy") { Adapters = new() { ["a"] = 0 } } };
        var busy = idle with { Pid = 2, Gpu = new(0.001, "3D") { Adapters = new() { ["a"] = 0, ["b"] = 0.001 } } };
        history.Append(sample with
        {
            Processes = [idle, busy, idle with { Pid = 3, Gpu = null }],
            Devices = new([], [new("a", 0, null), new("b", 15, null)])
        });
        var live = history.Read(new(0, 3, 0), latestOnly: true);
        await Assert.That(live.LatestProcesses![0].Gpu).IsEqualTo(idle.Gpu);
        clock.Seconds++;
        history.Append(sample);
        var point = history.Read(new(0, 3, 0)).Samples[0];
        var zero = point.TopMemory.Single(p => p.Pid == idle.Pid).Gpu;
        await Assert.That(zero?.Busy).IsEqualTo(0d);
        await Assert.That(zero!.Adapters).IsEmpty();
        await Assert.That(point.TopMemory.Single(p => p.Pid == 3).Gpu).IsNull();
        await Assert.That(point.TopGraphics["a"]).IsEmpty();
        await Assert.That(point.TopGraphics["b"].Single()).IsEqualTo(busy);
        var filtered = history.Read(new(0, 3, idle.Pid)).Samples[0];
        await Assert.That(filtered.TopMemory.Single().Gpu?.Busy).IsEqualTo(0d);
        await Assert.That(ReferenceEquals(filtered.TopMemory.Single().Gpu, zero)).IsTrue();
        await Assert.That(history.Read(new(0, 3, 3)).Samples[0].TopMemory.Single().Gpu).IsNull();
        await Assert.That(filtered.Devices).IsEqualTo(point.Devices);
    }

    [Test]
    public async Task IdentitySharingStopsAtParentChangesExitAndPidReuse()
    {
        var history = new ProcessHistory();
        var first = Sample(2, 42).Processes[0] with { StartedAtUtc = DateTimeOffset.UnixEpoch, ParentPid = 7, ParentName = "editor" };
        var original = history.Pack([first])[0];
        var changed = history.Pack([first with { Threads = 12 }])[0];
        await Assert.That(ReferenceEquals(original.Identity, changed.Identity)).IsTrue();
        var orphan = first with { ParentAlive = false, ParentName = "<DEAD:7>" };
        var next = history.Pack([orphan])[0];
        await Assert.That(next.Restore()).IsEqualTo(orphan);
        var replacement = orphan with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddTicks(1) };
        var reused = history.Pack([replacement])[0];
        await Assert.That(reused.Restore()).IsEqualTo(replacement);
        history.Pack([]);
        await Assert.That(ReferenceEquals(history.Pack([replacement])[0].Identity, reused.Identity)).IsFalse();
        await Assert.That(original.Restore()).IsEqualTo(first);
    }

    [Test]
    [Arguments(null)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PackedNumbersKeepTheirBitsAcrossMemoryFormatChanges(bool? available)
    {
        var storage = new ProcessHistory();
        var row = Sample(0, 7).Processes.Single() with { StartedAtUtc = DateTimeOffset.UnixEpoch, HasCpuRate = available };
        double[] boundaries = [0, 0.1, 99.9, 100, 102.4, -0.0, -0.1, 0.123456, double.Epsilon,
            double.MaxValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity,
            int.MaxValue / 10d, int.MaxValue / 10d + 0.1];
        foreach (double value in boundaries)
        {
            var input = row with { CpuPct = value, WorkingSetMb = value };
            var first = storage.Pack([input]);
            var second = storage.Pack([input with { WorkingSetMb = 10, PrivateMemoryMb = value }]);
            long bits = BitConverter.DoubleToInt64Bits(value);
            await Assert.That(BitConverter.DoubleToInt64Bits(first[0].WorkingSetMb)).IsEqualTo(bits);
            await Assert.That(BitConverter.DoubleToInt64Bits(second[0].PrivateMemoryMb)).IsEqualTo(bits);
            var restored = second[0].Restore();
            await Assert.That(BitConverter.DoubleToInt64Bits(restored.CpuPct)).IsEqualTo(bits);
            await Assert.That(restored.HasCpuRate).IsEqualTo(available);
        }
    }

    [Test]
    public async Task AdjacentMeasurementsKeepIndependentValuesAndAvailability()
    {
        var history = new ProcessHistory();
        var first = Sample(0, 7).Processes.Single() with { StartedAtUtc = DateTimeOffset.UnixEpoch, Handles = 0 };
        var changes = new[]
        {
            first with { WorkingSetMb = 15.1 },
            first with { PrivateMemoryMb = 23.45 },
            first with { CpuPct = 0.01 },
            first with { ReadKbPerSec = 1 },
            first with { WriteKbPerSec = 2 },
            first with { Threads = 8 },
            first with { Handles = 15 },
            first with { Handles = null },
            first with { TotalReadGb = 3 },
            first with { TotalReadGb = null },
            first with { TotalWriteGb = 4 },
            first with { TotalWriteGb = null },
            first with { HasCpuRate = false },
            first with { HasReadRate = null },
            first with { HasWriteRate = null },
            first with { DiskBytesPerSec = 0 },
            first with { DiskBytesPerSec = 12.34 },
            first with { NetworkBitsPerSec = 0 },
            first with { NetworkBitsPerSec = 42 },
            first with { Traffic = NetworkTraffic.Idle, NetworkBitsPerSec = 0 },
            first with { Traffic = new(0, 0, NetworkRole.ManualRelay), NetworkBitsPerSec = 0 },
            first with { Gpu = new(5, "Copy") }
        };
        var original = history.Pack([first]).Single();
        foreach (var changed in changes)
        {
            var packed = history.Pack([changed]).Single();
            await Assert.That(history.Pack([first]).Single().Restore()).IsEqualTo(first);
            await Assert.That(packed.Restore()).IsEqualTo(changed);
        }
        foreach (var changed in changes)
            await Assert.That(history.Pack([changed]).Single().Restore()).IsEqualTo(changed);
        await Assert.That(original.Restore()).IsEqualTo(first);
    }
}
