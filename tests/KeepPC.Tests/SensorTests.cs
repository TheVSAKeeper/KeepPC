using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class SensorTests
{
    [Test]
    [Arguments(true, 96, true)]
    [Arguments(true, 32, false)]
    [Arguments(false, 96, false)]
    public async Task CacheMatchesThePhysicalCoreByGroupAndMask(bool amd, int mb, bool stacked)
    {
        var data = new byte[104];
        BitConverter.TryWriteBytes(data.AsSpan(4), 48);
        data[30] = 1;
        data[32] = 5;
        data[40] = 1;
        data[48] = 2;
        data[52] = 56;
        data[56] = 3;
        BitConverter.TryWriteBytes(data.AsSpan(60), mb * 1048576);
        data[88] = 15;
        data[96] = 1;
        var core = DeviceInventory.ParseTopology(data, amd)!.Groups.Single();
        await Assert.That(core.Contains(1, 2)).IsTrue();
        await Assert.That(core.Contains(1, 1)).IsFalse();
        await Assert.That(core.Contains(0, 2)).IsFalse();
        await Assert.That(core.Stacked).IsEqualTo(stacked);
        await Assert.That(DeviceInventory.ParseTopology(data.AsSpan(0, 100), amd)).IsNull();
    }

    [Test]
    [Arguments(0, 62d)]
    [Arguments(1, 150d)]
    public async Task MaximumUsesCoreTempUnits(int fahrenheit, double value)
    {
        var bytes = new byte[2686];
        BitConverter.TryWriteBytes(bytes.AsSpan(1536), 2);
        BitConverter.TryWriteBytes(bytes.AsSpan(1540), 1);
        BitConverter.TryWriteBytes(bytes.AsSpan(1544), 35f);
        BitConverter.TryWriteBytes(bytes.AsSpan(1548), (float)value);
        bytes[2684] = (byte)fahrenheit;
        await Assert.That(CoreTemperature.Maximum(bytes)).IsEqualTo(fahrenheit == 0 ? value : (value - 32) * 5 / 9);
        bytes[2685] = 1;
        await Assert.That(CoreTemperature.Maximum(bytes)).IsNull();
    }

    [Test]
    [Arguments(37, 37d)]
    [Arguments(0, 0d)]
    [Arguments(-32768, null)]
    public async Task DiskReadingRequiresTheDeviceSensor(int raw, double? expected)
    {
        var data = new byte[40];
        data[12] = 1;
        BitConverter.TryWriteBytes(data.AsSpan(26), (short)raw);
        await Assert.That(DeviceInventory.Temperature(data)).IsEqualTo(expected);
        data[24] = 1;
        await Assert.That(DeviceInventory.Temperature(data)).IsNull();
        await Assert.That(DeviceInventory.Temperature(data.AsSpan(0, 12))).IsNull();
    }
}
