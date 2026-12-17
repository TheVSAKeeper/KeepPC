using KeepPC.Core;

namespace KeepPC.Tests;

public sealed class DeviceActivityTests
{
    [Test]
    [Arguments(4200, 120d, 5040d)]
    [Arguments(4200, 75d, 3150d)]
    [Arguments(4200, 0d, 0d)]
    [Arguments(4200, null, null)]
    [Arguments(null, 100d, null)]
    [Arguments(0, 100d, null)]
    [Arguments(4200, double.NaN, null)]
    [Arguments(4200, -1d, null)]
    public async Task FrequencyTracksPerformanceIncludingBoost(int? nominal, double? performance, double? expected)
    {
        await Assert.That(CpuSummary.EstimateFrequencyMhz(nominal, performance)).IsEqualTo(expected);
    }

    [Test]
    public async Task LogicalProcessorsExcludeTotalsAndKeepGroupIdentity()
    {
        var loads = CpuSummary.ReadProcessors(new Dictionary<string, double>
        {
            ["1,0"] = 33,
            ["0,10"] = 101,
            ["0,2"] = 0,
            ["0,_Total"] = 11,
            ["_Total"] = 42,
            ["0,0"] = double.NaN,
            ["bad"] = 3
        });
        await Assert.That(loads.Length).IsEqualTo(3);
        await Assert.That(loads[0]).IsEqualTo(new ProcessorLoad(0, 2, 0));
        await Assert.That(loads[1]).IsEqualTo(new ProcessorLoad(0, 10, 100));
        await Assert.That(loads[2]).IsEqualTo(new ProcessorLoad(1, 0, 33));
    }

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
        await Assert.That(activity.Graphics[0].Engines!["3D"]).IsEqualTo(55d);
        await Assert.That(activity.Graphics[0].Engines!["Copy"]).IsEqualTo(40d);
        await Assert.That(activity.Graphics[0].DedicatedMb).IsEqualTo(1d);
        await Assert.That(activity.Graphics[1].BusyPct).IsNull();
        await Assert.That(activity.Network.Single().ReceiveBps).IsEqualTo(960d);
        await Assert.That(activity.Network.Single().SendBps).IsNull();
    }
}
