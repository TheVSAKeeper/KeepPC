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
    [Arguments(0, 0, 0, 0, 0, null, null, null, null)]
    [Arguments(256, 128, 4096, 0, 0, 384d, 4096d, null, null)]
    [Arguments(0, 0, 0, 3200, 955, null, null, 3200, 95.5d)]
    [Arguments(16384, 0, 32768, 3000, 900, 16384d, 32768d, 3000, 90d)]
    public async Task AdapterLimitsAreIndependent(int video, int system, int shared, int fan, int temp,
        double? dedicatedMb, double? sharedMb, int? rpm, double? celsius)
    {
        const long mb = 1048576;
        var limits = GraphicsAdapter.Limits(video * mb, system * mb, shared * mb, fan, temp);
        await Assert.That(limits?.DedicatedMb).IsEqualTo(dedicatedMb);
        await Assert.That(limits?.SharedMb).IsEqualTo(sharedMb);
        await Assert.That(limits?.FanRpm).IsEqualTo(rpm);
        await Assert.That(limits?.TemperatureC).IsEqualTo(celsius);
    }

    [Test]
    public async Task CoreTempLimitNeedsKnownCelsiusLimitsForAllPackages()
    {
        var bytes = new byte[2686];
        BitConverter.TryWriteBytes(bytes.AsSpan(1536), 4);
        BitConverter.TryWriteBytes(bytes.AsSpan(1540), 2);
        BitConverter.TryWriteBytes(bytes.AsSpan(1024), 95);
        await Assert.That(CoreTemperature.Limit(bytes)).IsNull();
        BitConverter.TryWriteBytes(bytes.AsSpan(1028), 100);
        await Assert.That(CoreTemperature.Limit(bytes)).IsEqualTo(100d);
        bytes[2684] = 1;
        await Assert.That(CoreTemperature.Limit(bytes)).IsNull();
        await Assert.That(CoreTemperature.Limit(bytes.AsSpan(0, 100))).IsNull();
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
        await Assert.That(DeviceInventory.ReadSensor(data).Value).IsEqualTo(expected);
        await Assert.That(DeviceInventory.ReadSensor(data).Limit).IsNull();
        data[8] = 86;
        await Assert.That(DeviceInventory.ReadSensor(data).Limit).IsEqualTo(86d);
        data[24] = 1;
        await Assert.That(DeviceInventory.ReadSensor(data).Value).IsNull();
        await Assert.That(DeviceInventory.ReadSensor(data.AsSpan(0, 12)).Limit).IsNull();
    }
}
