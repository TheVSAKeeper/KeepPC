using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class CpuTopologyTests
{
    [Test]
    [Arguments(4)]
    [Arguments(8)]
    public async Task AssignsSharedCacheAcrossGroupsWithoutCountingItTwice(int pointerSize)
    {
        var core0 = Processor(0, pointerSize, 0, (0, 3));
        var core1 = Processor(0, pointerSize, 4, (1, 0x30));
        var core2 = Processor(0, pointerSize, 4, (0, 4));
        var package = Processor(3, pointerSize, 0, (0, 7), (1, 0x30));
        var shared = Cache(pointerSize, 96, false, (0, 3), (1, 0x30));
        var separate = Cache(pointerSize, 32, true, (0, 4));
        var topology = NativeCpuTopology.Parse([.. core0, .. core1, .. core2, .. package, .. shared, .. separate], pointerSize, true)!;

        await Assert.That(topology.Cores).IsEqualTo(3);
        await Assert.That(topology.Sockets).IsEqualTo(1);
        await Assert.That(topology.L3Bytes).IsEqualTo(128L << 20);
        await Assert.That(topology.Groups.Select(core => core.EfficiencyClass)).IsEquivalentTo(new byte?[] { 0, 4, 4 });
        await Assert.That(topology.Groups.Select(core => core.L3Group)).IsEquivalentTo(new int?[] { 0, 0, 1 });
        await Assert.That(topology.Groups.Select(core => core.L3Bytes)).IsEquivalentTo(new long?[] { 96L << 20, 96L << 20, 32L << 20 });
        await Assert.That(topology.Groups.Select(core => core.HasVCache)).IsEquivalentTo(new bool?[] { true, true, false });
        await Assert.That(topology.Groups[1].Contains(1, 5)).IsTrue();
        await Assert.That(topology.Groups[1].Contains(0, 5)).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task KeepsUnknownTopologyWhenCacheAffinityIsPartialOrAmbiguous(bool overlapping)
    {
        var core = Processor(0, 8, 0, (2, 1UL << 63 | 1));
        var cache = Cache(8, 96, true, (2, 1));
        var full = overlapping ? Cache(8, 96, true, (2, 1UL << 63 | 1)) : [];
        var group = NativeCpuTopology.Parse([.. core, .. full, .. cache], 8, true)!.Groups.Single();
        await Assert.That(group.EfficiencyClass).IsNull();
        await Assert.That(group.L3Group).IsNull();
        await Assert.That(group.L3Bytes).IsNull();
        await Assert.That(group.HasVCache).IsNull();
        await Assert.That(group.Contains(2, 63)).IsTrue();
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task RejectsInvalidProcessorMaskCount(int count)
    {
        var core = Processor(0, 8, 0, (0, 1));
        BitConverter.TryWriteBytes(core.AsSpan(30), (ushort)count);
        await Assert.That(NativeCpuTopology.Parse(core, 8, null)).IsNull();
    }

    [Test]
    public async Task LeavesVCacheUnknownForUnrecognizedModelsAndSizes()
    {
        await Assert.That(NativeCpuTopology.VCacheLayout("AMD Ryzen 9 9950X3D 16-Core Processor")).IsTrue();
        await Assert.That(NativeCpuTopology.VCacheLayout("AMD Ryzen 9 9950X3D2 Dual Edition")).IsFalse();
        await Assert.That(NativeCpuTopology.VCacheLayout("AMD Ryzen 9 9999X3D")).IsNull();
        var core = Processor(0, 8, 0, (0, 3));
        var unknown = Cache(8, 96, true, (0, 3));
        var otherSize = Cache(8, 128, true, (0, 3));
        var baseCache = Cache(8, 32, true, (0, 3));
        await Assert.That(NativeCpuTopology.Parse([.. core, .. unknown], 8, null)!.Groups.Single().HasVCache).IsNull();
        await Assert.That(NativeCpuTopology.Parse([.. core, .. otherSize], 8, false)!.Groups.Single().HasVCache).IsNull();
        await Assert.That(NativeCpuTopology.Parse([.. core, .. baseCache], 8, true)!.Groups.Single().HasVCache).IsNull();
    }

    [Test]
    public async Task ReadsNativeWindowsTopology()
    {
        var topology = NativeCpuTopology.Read();
        await Assert.That(topology).IsNotNull();
        await Assert.That(topology!.Cores).IsGreaterThan(0);
        await Assert.That(topology.Sockets).IsGreaterThan(0);
        if (Environment.Is64BitProcess || !Environment.Is64BitOperatingSystem)
            await Assert.That(topology.Groups.Select(core => core.Core).Distinct().Count()).IsEqualTo(topology.Cores);
    }

    private static byte[] Processor(int relationship, int pointerSize, byte efficiency, params (ushort Group, ulong Mask)[] masks)
    {
        var record = Record(relationship, 32, pointerSize, masks);
        record[9] = efficiency;
        return record;
    }

    private static byte[] Cache(int pointerSize, int size, bool legacy, params (ushort Group, ulong Mask)[] masks)
    {
        var record = Record(2, 40, pointerSize, masks);
        record[8] = 3;
        BitConverter.TryWriteBytes(record.AsSpan(12), size << 20);
        if (legacy) record[38] = 0;
        return record;
    }

    private static byte[] Record(int relationship, int start, int pointerSize, (ushort Group, ulong Mask)[] masks)
    {
        int stride = pointerSize == 8 ? 16 : 12;
        var record = new byte[start + masks.Length * stride];
        BitConverter.TryWriteBytes(record, relationship);
        BitConverter.TryWriteBytes(record.AsSpan(4), record.Length);
        BitConverter.TryWriteBytes(record.AsSpan(start - 2), (ushort)masks.Length);
        for (int i = 0; i < masks.Length; i++)
        {
            var item = record.AsSpan(start + i * stride);
            if (pointerSize == 8) BitConverter.TryWriteBytes(item, masks[i].Mask);
            else BitConverter.TryWriteBytes(item, (uint)masks[i].Mask);
            BitConverter.TryWriteBytes(item[pointerSize..], masks[i].Group);
        }
        return record;
    }
}
