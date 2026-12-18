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
    public async Task AccountingMatchesCurrentProcessIdentity()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        var entries = ProcessAccounting.Read();
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        await Assert.That(entries[current.Id].Created).IsEqualTo(current.StartTime.ToFileTimeUtc());
        await Assert.That(entries[current.Id].Cycles).IsGreaterThan(0UL);
    }
}
