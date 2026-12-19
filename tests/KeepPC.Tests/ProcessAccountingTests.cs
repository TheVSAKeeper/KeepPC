using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class ProcessAccountingTests
{
    [Test]
    public async Task GpuSelectsBusiestHardwareEngineForEachPid()
    {
        var counters = new Dictionary<string, double>
        {
            ["pid_12_luid_a_phys_0_eng_0_engtype_3D"] = 20,
            ["pid_12_luid_a_phys_0_eng_1_engtype_Copy"] = 40,
            ["pid_13_luid_b_phys_0_eng_1_engtype_Copy"] = 80
        };
        var readings = KeepPC.Core.ProcessGpu.Read(counters, new([], [new("luid_a_phys_0", 40, null), new("luid_b_phys_0", 80, null, Hardware: false)]));
        await Assert.That(readings.Single().Value.Engine).IsEqualTo("GPU 0 · Copy");
        await Assert.That(readings[12].Busy).IsEqualTo(40d);
    }

    [Test]
    public async Task RatesRequireMatchingLifetimesAndIndependentBaselines()
    {
        var current = new ProcessAccounting(7, 100, 50, 0, false);
        var previous = current with { Disk = 80, Network = 40 };
        await Assert.That(current.Since(previous, 7, 2)).IsEqualTo(((double?)10, (double?)40));
        await Assert.That(current.Since(default, 7, 2)).IsEqualTo(default((double?, double?)));
        await Assert.That(current.Since(previous with { Created = 6 }, 7, 2)).IsEqualTo(default((double?, double?)));
        await Assert.That(current.Since(current with { Disk = 101 }, 7, 2)).IsEqualTo(((double?)null, (double?)0));
    }

    [Test]
    public async Task ExtendedHeaderKeepsIndependentTransfersAndRejectsBadName()
    {
        byte[] buffer = new byte[256];
        BitConverter.TryWriteBytes(buffer.AsSpan(40), 13L);
        BitConverter.TryWriteBytes(buffer.AsSpan(48), 17L);
        BitConverter.TryWriteBytes(buffer.AsSpan(232), -1L);
        var row = ProcessAccounting.Parse(buffer, 0, 123)[0];
        await Assert.That(row.Counters.CpuTicks).IsEqualTo(30L);
        await Assert.That(row.Counters.ReadBytes).IsNull();
        await Assert.That(row.Counters.WriteBytes).IsEqualTo(0UL);
        await Assert.That(row.Accounting.Disk).IsNull();
        buffer[56] = 2;
        await Assert.That(() => ProcessAccounting.Parse(buffer, 0, 123)).Throws<InvalidDataException>();
    }

    [Test]
    [Arguments(-1)]
    [Arguments(128)]
    [Arguments(256)]
    [Arguments(512)]
    public async Task InitialSnapshotRejectsOffsetsWithoutACompleteNextRow(int next)
    {
        byte[] buffer = new byte[256];
        BitConverter.TryWriteBytes(buffer, next);
        await Assert.That(() => ProcessAccounting.Parse(buffer, 0, 123)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task RotationForgetsExitedPidsAndOldTrendsWithoutChangingTheBaseline()
    {
        static byte[] Frame(params (int Pid, long Created)[] rows)
        {
            var data = new byte[256 * rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = data.AsSpan(i * 256, 256);
                BitConverter.TryWriteBytes(row, i + 1 == rows.Length ? 0 : 256);
                BitConverter.TryWriteBytes(row[80..], rows[i].Pid);
                BitConverter.TryWriteBytes(row[32..], rows[i].Created);
            }
            return data;
        }

        var first = ProcessAccounting.Parse(Frame((7, 42), (10, 55)), 0, 100);
        first[7] = first[7] with { Trend = 20 };
        var second = ProcessAccounting.Parse(Frame((7, 42), (20, 66)), 0, 200, first);
        var old = first[7];
        var third = ProcessAccounting.Parse(Frame((7, 71)), 0, 300, second, first);
        await Assert.That(ReferenceEquals(first, third)).IsTrue();
        await Assert.That(third.Keys.Single()).IsEqualTo(7);
        await Assert.That(third[7].Trend).IsNull();
        await Assert.That(third[7].Counters.Since(second[7].Counters, 4).CpuPct).IsNull();
        await Assert.That(old.Trend).IsEqualTo(20d);
        await Assert.That(old.Counters.Creation).IsEqualTo(42L);
        await Assert.That(second.Count).IsEqualTo(2);
        await Assert.That(second[7].Counters.Timestamp).IsEqualTo(200L);
        await Assert.That(() => ProcessAccounting.Parse(Frame((7, 71)), 0, 400, second, second)).Throws<ArgumentException>();
        await Assert.That(second.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments(7, 1000000, 0.5)]
    [Arguments(7, 2000000, 0.0)]
    [Arguments(7, 3000000, null)]
    [Arguments(6, 1000000, null)]
    public async Task PowerRequiresSameLifetimeAndMonotonicCycles(int created, int cycles, double? expected)
    {
        var current = new ProcessAccounting(7, 0, 0, 2000000, false);
        await Assert.That(current.PowerSince(current with { Created = created, Cycles = (ulong)cycles }, 2)).IsEqualTo(expected);
    }

    [Test]
    public async Task AccountingMatchesCurrentProcessIdentity()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        byte[]? buffer = null;
        var entries = WindowsSampler.CaptureProcessSnapshot(ref buffer);
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        await Assert.That(entries[current.Id].Counters.Creation).IsEqualTo(current.StartTime.ToFileTimeUtc());
        var row = entries[current.Id];
        await Assert.That(row.Name).IsEqualTo(current.ProcessName);
        await Assert.That(row.Threads).IsGreaterThan(0);
        await Assert.That(row.Handles).IsGreaterThan(0);
        await Assert.That(row.WorkingSetBytes).IsGreaterThan(0L);
        await Assert.That(row.PrivateBytes).IsGreaterThan(0L);
        await Assert.That(row.ParentPid).IsEqualTo(Win32.GetProcessParentMap()[current.Id].ParentPid);
        await Assert.That(entries[current.Id].Accounting.Cycles).IsGreaterThan(0UL);
    }
}
