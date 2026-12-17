using KeepPC.Core;

namespace KeepPC.Tests;

public sealed class DeviceActivityTests
{
    [Test]
    public async Task BusiestEnginePerAdapter()
    {
        var activity = DeviceActivity.FromCounters(new Dictionary<string, double> { ["LAN"] = 120 },
            new Dictionary<string, double>(), new Dictionary<string, double>
            {
                ["pid_12_luid_A_phys_0_eng_0_engtype_3D"] = 20,
                ["pid_34_luid_A_phys_0_eng_0_engtype_3D"] = 35,
                ["pid_12_luid_A_phys_0_eng_1_engtype_Copy"] = 40,
                ["malformed"] = 99
            }, new Dictionary<string, double> { ["luid_A_phys_0"] = 1048576, ["luid_B_phys_0"] = 0 });
        await Assert.That(activity.Graphics[0].BusyPct).IsEqualTo(55d);
        await Assert.That(activity.Graphics[0].DedicatedMb).IsEqualTo(1d);
        await Assert.That(activity.Graphics[1].BusyPct).IsNull();
        await Assert.That(activity.Network.Single().ReceiveBps).IsEqualTo(960d);
        await Assert.That(activity.Network.Single().SendBps).IsNull();
    }
}
