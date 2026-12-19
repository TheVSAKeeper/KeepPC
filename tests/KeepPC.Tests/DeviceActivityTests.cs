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
            ["0,7,1"] = 44,
            [",4"] = 1,
            ["0,"] = 1,
            ["bad"] = 3
        });
        await Assert.That(loads.Length).IsEqualTo(3);
        await Assert.That(loads[0]).IsEqualTo(new ProcessorLoad(0, 2, 0));
        await Assert.That(loads[1]).IsEqualTo(new ProcessorLoad(0, 10, 100));
        await Assert.That(loads[2]).IsEqualTo(new ProcessorLoad(1, 0, 33));
    }

    [Test]
    public async Task RepeatedEngineNamesKeepAdapterAndProcessBoundaries()
    {
        var counters = new Dictionary<string, double>
        {
            ["pid_12_luid_A_eng_1_engtype_3D"] = 14.5,
            ["pid_34_luid_A_eng_1_engtype_3D"] = 26.4,
            ["pid_12_luid_A_eng_2_engtype_3D"] = 40,
            ["pid_12_luid_B_eng_1_engtype_3D"] = 60,
            ["pid_34_luid_B_eng_1_engtype_3D"] = 55,
            ["pid_45_luid_B_eng_5_engtype_Copy"] = 0,
            ["pid_12_luid_C_eng_1"] = 50
        };
        var empty = new Dictionary<string, double>();
        var devices = DeviceActivity.FromCounters(empty, empty, counters, empty);
        var graphics = devices.Graphics.ToDictionary(g => g.Id);
        await Assert.That(graphics["luid_A"].Engines!["3D"]).IsEqualTo(40.9);
        await Assert.That(graphics["luid_B"].BusyPct).IsEqualTo(100d);
        await Assert.That(graphics["luid_B"].Engines!["Copy"]).IsEqualTo(0d);
        await Assert.That(graphics["luid_C"].BusyPct).IsEqualTo(50d);
        await Assert.That(graphics["luid_C"].Engines).IsNull();
        var processes = ProcessGpu.Read(counters, devices);
        await Assert.That(processes[12].Adapters["luid_A"]).IsEqualTo(40d);
        await Assert.That(processes[12].Adapters["luid_B"]).IsEqualTo(60d);
        await Assert.That(processes[12].Engine).IsEqualTo("GPU 1 · 3D");
        await Assert.That(processes[12].Adapters.ContainsKey("luid_C")).IsFalse();
        await Assert.That(processes[45].Busy).IsEqualTo(0d);
    }

    [Test]
    [Arguments(0d, "GPU 0 · 3D")]
    [Arguments(60d, "GPU 0 · 3D")]
    [Arguments(80d, "GPU 1 · Copy")]
    public async Task ProcessGpuKeepsAdapterPeaksWithinOneSample(double copy, string expectedEngine)
    {
        var devices = new DeviceActivity([], [new("luid_A", null, null), new("luid_B", null, null)]);
        var counters = new Dictionary<string, double>
        {
            ["pid_12_luid_A_eng_1_engtype_3D"] = 60,
            ["pid_12_luid_B_eng_2_engtype_Copy"] = copy,
            ["pid_12_luid_A_eng_3_engtype_Decode"] = 40,
            ["pid_34_luid_A_eng_1_engtype_3D"] = 10
        };

        var first = ProcessGpu.Read(counters, devices);
        var next = ProcessGpu.Read(counters, devices);
        first[12].Adapters.Clear();

        await Assert.That(first[34].Adapters["luid_A"]).IsEqualTo(10d);
        await Assert.That(next[12].Engine).IsEqualTo(expectedEngine);
        await Assert.That(next[12].Adapters["luid_A"]).IsEqualTo(60d);
        await Assert.That(next[12].Adapters["luid_B"]).IsEqualTo(copy);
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
