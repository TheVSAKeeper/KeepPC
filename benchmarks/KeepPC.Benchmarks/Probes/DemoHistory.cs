using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks.Probes;

// One synthetic workload for gallery, view replay and pipe queries. Never use a machine snapshot as a fixture.
internal static class DemoHistory
{
    internal const int Length = 60;
    private static readonly string[] Names =
        ["Studio", "Preview", "Render", "Render", "Browser", "Browser", "Editor", "Proxy", "Explorer", "Audio", "Images", "VPN"];

    private static readonly DateTimeOffset Source = new(2026, 1, 19, 12, 30, 0, TimeSpan.Zero);
    private static readonly CpuTopology Topology = new(8, 1, 512 * 1024, 8 << 20, 32 << 20)
    {
        Groups = Enumerable.Range(0, 8).Select(i => new CoreAffinity(0, 3UL << (2 * i), i, 16 << 20, i < 4)
        { L3Group = i / 4, EfficiencyClass = (byte)(i / 4) }).ToArray()
    };

    internal static LiveSample Frame(int second)
    {
        double wave = 0.5 + 0.25 * Math.Sin(second / 4d) + 0.2 * Math.Cos(second / 7d);
        double busy = 15 + wave * 40;
        double rx = second switch
        {
            38 => 62.5e6,
            > 38 and <= Length => 40e6 + 8e6 * Math.Sin(second / 1.5),
            _ => 12e6 * wave
        };
        double tx = 6e6 * (1 - wave);
        var rows = new ProcessLiveEntry[Names.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            double fraction = i < 5 ? (5 - i) / 15d : 0;
            var traffic = i switch
            {
                7 => new NetworkTraffic(rx * 0.65, tx * 0.65, NetworkRole.AutomaticRelay),
                11 => new NetworkTraffic(rx * 0.35, tx * 0.35, NetworkRole.ManualRelay),
                _ => new NetworkTraffic(rx * fraction, tx * fraction)
            };
            double weight = (rows.Length - i) * 2d / (rows.Length * (rows.Length + 1));
            rows[i] = MonitorFixture.Process(40000 + i, Names[i], busy * weight) with
            {
                StartedAtUtc = Source.AddMinutes(-60 + i),
                WorkingSetMb = 1600d / (i + 1),
                PrivateMemoryMb = 1300d / (i + 1),
                ReadKbPerSec = 20 * busy / (i + 1),
                WriteKbPerSec = 4 * busy / (i + 1),
                DiskBytesPerSec = 65536 * busy / (i + 1),
                Traffic = traffic,
                Gpu = i < 3 ? new ProcessGpu(busy / (i + 2), "GPU 0 · 3D")
                { Adapters = new() { ["gpu0"] = busy / (i + 2) } } : null
            };
        }
        var cpu = new CpuSummary(busy, busy + 5, 3650 + 300 * wave, 16)
        {
            Processors = Enumerable.Range(0, 16).Select(i => new ProcessorLoad(0, i, 50 + 45 * Math.Sin(i + second / 5d))).ToArray(),
            Topology = Topology,
            CoreTempMaxC = 56,
            CoreTempLimitC = 95,
            Handles = 8650,
            Threads = 675,
            Uptime = TimeSpan.FromHours(5)
        };
        var gpu = new GraphicsActivity("gpu0", busy, 2048, "Graphics Adapter", 52, true, 128,
            new Dictionary<string, double> { ["3D"] = busy, ["Copy"] = busy / 4 }, 1500, 950, 42);
        var devices = new DeviceActivity([new NetworkActivity("Ethernet", rx, tx, true, 1_000_000_000, "Ethernet") { External = true }],
            [gpu with { Limits = new(16384, 8192, 90, 3000) }, gpu with { Id = "gpu1", Name = "Integrated Graphics" }])
        { Traffic = new(NetworkSource.Events, NetworkTraffic.Idle) };
        return MonitorFixture.Sample(second, rows, cpu, devices) with
        {
            CapturedAtUtc = Source.AddSeconds(second),
            PhysicalDisks = [new PhysicalDiskSummary("0 C:", busy, busy / 8, 0.5, busy, "SSD", "NVMe", 0.4,
                512_000_000_000, 42) { TemperatureLimitC = 80 }]
        };
    }

    internal static Func<int, LiveSample> Workload(int count)
    {
        var background = MonitorFixture.Processes(count - Names.Length);
        return second =>
        {
            var sample = Frame(second);
            return sample with { Processes = [.. sample.Processes, .. background] };
        };
    }

    internal static HistoryReport Report()
    {
        var history = MonitorFixture.Capture(Length, TimeSpan.FromMinutes(15), Frame);
        var report = history.Read(new HistoryQuery(0, Names.Length, 0));
        return report with
        {
            SessionId = SourceId,
            Samples = report.Samples.Select(p => p with { SourceSessionId = SourceId }).ToArray()
        };
    }

    private static readonly Guid SourceId = new("64620d09-16ea-4c8b-9c96-5a8bf807cf9e");
}
