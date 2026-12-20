using System.Runtime.InteropServices;
using System.Text;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class PdhSamplerTests
{
    private const int Address = 0x10000;
    private const int ItemSize = 24;

    [Test]
    public async Task CounterValuesMatchWindowsSdkX64()
    {
        await Assert.That(Marshal.SizeOf<Win32.PdhFmtCounterValueItem>()).IsEqualTo(ItemSize);
        await Assert.That(Marshal.OffsetOf<Win32.PdhFmtCounterValueItem>(nameof(Win32.PdhFmtCounterValueItem.NamePtr)).ToInt32()).IsEqualTo(0);
        await Assert.That(Marshal.OffsetOf<Win32.PdhFmtCounterValueItem>(nameof(Win32.PdhFmtCounterValueItem.FmtValue)).ToInt32()).IsEqualTo(8);
        await Assert.That(Marshal.SizeOf<Win32.PdhFmtCounterValue>()).IsEqualTo(16);
        await Assert.That(Marshal.OffsetOf<Win32.PdhFmtCounterValue>(nameof(Win32.PdhFmtCounterValue.CStatus)).ToInt32()).IsEqualTo(0);
        await Assert.That(Marshal.OffsetOf<Win32.PdhFmtCounterValue>(nameof(Win32.PdhFmtCounterValue.DoubleValue)).ToInt32()).IsEqualTo(8);
    }

    private static byte[] Buffer(params (string Name, double Value, int Status)[] items)
    {
        int offset = items.Length * ItemSize;
        var buffer = new byte[offset + items.Sum(item => 2 * (item.Name.Length + 1))];
        for (int i = 0; i < items.Length; i++)
        {
            var row = buffer.AsSpan(i * ItemSize, ItemSize);
            BitConverter.TryWriteBytes(row, (long)Address + offset);
            BitConverter.TryWriteBytes(row[8..], items[i].Status);
            BitConverter.TryWriteBytes(row[16..], items[i].Value);
            offset += Encoding.Unicode.GetBytes(items[i].Name, buffer.AsSpan(offset)) + 2;
        }
        return buffer;
    }

    [Test]
    public async Task OnlyNamesAreReusedAcrossCollections()
    {
        var first = PdhSampler.ParseArray(Buffer(("A", 10, 0), ("GPU", 21, 0), ("B", 3, 0), ("C", 4, 0)), Address, 4);
        var next = PdhSampler.ParseArray(Buffer(("GPU", 0, 1), ("a", 9, 0), ("B", 1, 2), ("Сеть", 5, 0)), Address, 4, first);
        await Assert.That(next.Count).IsEqualTo(3);
        await Assert.That(ReferenceEquals(first.Keys.Single(k => k == "GPU"), next.Keys.First())).IsTrue();
        await Assert.That(next["gpu"]).IsEqualTo(0d);
        await Assert.That(next.Keys.Contains("a", StringComparer.Ordinal)).IsTrue();
        await Assert.That(next["Сеть"]).IsEqualTo(5d);
        await Assert.That(next.ContainsKey("B") || next.ContainsKey("C")).IsFalse();
        await Assert.That(first["GPU"]).IsEqualTo(21d);
    }

    [Test]
    public async Task RecycledBuffersPreserveThePreviousReadingAndDropExpiredCounters()
    {
        var first = PdhSampler.ParseArray(Buffer(("A", 12, 0), ("GPU", 2, 0)), Address, 2);
        var second = PdhSampler.ParseArray(Buffer(("GPU", 8, 0), ("B", 3, 0)), Address, 2, first);
        var third = PdhSampler.ParseArray(Buffer(("GPU", 0, 1), ("B", 7, 2)), Address, 2, second, first);
        await Assert.That(ReferenceEquals(first, third)).IsTrue();
        await Assert.That(ReferenceEquals(second.Keys.First(), third.Keys.Single())).IsTrue();
        await Assert.That(third["gpu"]).IsEqualTo(0d);
        await Assert.That(second["GPU"]).IsEqualTo(8d);
        await Assert.That(second["B"]).IsEqualTo(3d);

        var missing = PdhSampler.ParseArray([], Address, 1, third, second);
        await Assert.That(missing).IsEmpty();
        await Assert.That(() => PdhSampler.ParseArray([], Address, 0, third, third)).Throws<ArgumentException>();
        await Assert.That(third["GPU"]).IsEqualTo(0d);
    }

    [Test]
    public async Task SamplerKeepsIndependentBuffersAndForgetsMissingCounters()
    {
        using var sampler = new PdhSampler();
        IReadOnlyDictionary<string, double> Read(string key, double value) =>
            sampler.Decode(new(key, Buffer(("instance", value, 0)), Address, 1));

        var first = Read("gpu", 1);
        var disk = Read("disk", 2);
        var prior = Read("gpu", 3);
        var next = Read("gpu", 4);
        await Assert.That(ReferenceEquals(first, next)).IsTrue();
        await Assert.That(prior["instance"]).IsEqualTo(3d);
        await Assert.That(sampler.Decode(new("gpu", [], 0, 0))).IsEmpty();
        await Assert.That(ReferenceEquals(prior, Read("gpu", 5))).IsFalse();
        await Assert.That(next["instance"]).IsEqualTo(4d);
        await Assert.That(disk["instance"]).IsEqualTo(2d);
    }

    [Test]
    [Arguments(-2)]
    [Arguments(0)]
    [Arguments(25)]
    [Arguments(28)]
    public async Task NamesOutsideTheStringAreaAreIgnored(int offset)
    {
        var buffer = Buffer(("A", 1, 0));
        BitConverter.TryWriteBytes(buffer, (long)Address + offset);
        await Assert.That(PdhSampler.ParseArray(buffer, Address, 1)).IsEmpty();
    }

    [Test]
    public async Task IncompleteBuffersCannotProvideValues()
    {
        var buffer = Buffer(("A", 1, 0));
        await Assert.That(PdhSampler.ParseArray(buffer.AsSpan(0, buffer.Length - 2), Address, 1)).IsEmpty();
        await Assert.That(PdhSampler.ParseArray(buffer, Address, uint.MaxValue)).IsEmpty();
    }
}
