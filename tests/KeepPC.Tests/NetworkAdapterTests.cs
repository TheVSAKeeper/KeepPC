using KeepPC.Core;
using KeepPC.Windows;
using KeepPC.Wpf;
using static KeepPC.Tests.ShellTests;

namespace KeepPC.Tests;

public sealed class NetworkAdapterTests
{
    [Test]
    [Arguments(6, 5, true, false)]
    [Arguments(71, 1, true, false)]
    [Arguments(6, 2, false, true)]
    [Arguments(6, 0, false, false)]
    [Arguments(24, 0, false, true)]
    [Arguments(53, 0, false, false)]
    [Arguments(131, 1, false, false)]
    public async Task WindowsInterfaceFlags(int type, int flags, bool hardware, bool filter)
    {
        var row = new NetworkAdapters.InterfaceRow { Type = (uint)type, Flags = (byte)flags };
        await Assert.That(row.Hardware).IsEqualTo(hardware);
        await Assert.That(row.Filter).IsEqualTo(filter);
    }

    [Test]
    [Arguments(1, 120, 100, 2, 80d, 0d)]
    [Arguments(1, 80, 110, 2, null, 40d)]
    [Arguments(2, 200, 200, 2, null, null)]
    [Arguments(1, 200, 200, 0, null, null)]
    public async Task DeltasRespectIdentityAndCounterReset(int id, int rx, int tx, int seconds, double? received, double? sent)
    {
        var now = new NetworkAdapters.Counts((ulong)id, (ulong)rx, (ulong)tx);
        var rate = now.Since(new(1, 100, 100), seconds);
        await Assert.That(rate).IsEqualTo(new NetworkTotals(received, sent));
        await Assert.That(now.Since(default, seconds)).IsEqualTo(default(NetworkTotals));
    }

    [Test]
    public async Task ExternalGraphCountsOnlyConnectedHardwareAndKeepsTunnelSeparate()
    {
        var report = Report(Guid.NewGuid(), 1);
        var point = report.Samples[0] with
        {
            Devices = new([
                new("LAN", 8, 24, true) { External = true },
                new("Wi-Fi", 40, 0, true) { External = true },
                new("VPN", 48, 24, true) { External = false },
                new("Unused", 500, 33, false) { External = true },
                new("Unknown", 500, 33)
            ], [])
        };
        var metrics = Metric.Available(point).Where(m => m.Kind == ResourceKind.Network).ToArray();
        var external = metrics.Single(m => m.IsExternalNetwork);
        await Assert.That(external.Read(point)).IsEqualTo(48d);
        await Assert.That(external.Send!(point)).IsEqualTo(24d);
        await Assert.That(metrics.Single(m => m.AdapterName == "VPN").Read(point)).IsEqualTo(48d);
        await Assert.That(metrics.Any(m => m.AdapterName == "Unused")).IsFalse();
        var partial = new DeviceActivity([new("LAN", null, 0, true) { External = true }], []);
        await Assert.That(partial.ExternalNetwork).IsEqualTo(new NetworkTotals(null, 0));
        await Assert.That(new DeviceActivity([new("Unknown", 42, 0, true)], []).ExternalNetwork).IsEqualTo(default(NetworkTotals));
    }
}
