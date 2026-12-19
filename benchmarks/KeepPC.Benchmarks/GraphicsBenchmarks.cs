using BenchmarkDotNet.Attributes;
using KeepPC.Core;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class GraphicsBenchmarks
{
    private readonly Dictionary<string, double> _empty = [];
    private readonly Dictionary<string, double> _engines = [];
    private DeviceActivity _devices = null!;

    [GlobalSetup]
    public void Setup()
    {
        for (int pid = 1; pid <= 36; pid++)
        {
            for (int engine = 0; engine < 16; engine++)
            {
                string type = engine % 2 == 0 ? "3D" : "Copy";
                double busy = pid % 12 == 0 && engine == 6 ? 26.4 : 0;
                _engines.Add($"pid_{pid}_luid_0x00000000_0x0000fdec_phys_0_eng_{engine}_engtype_{type}", busy);
            }
        }
        _devices = ReadGraphics();
        if (_devices.Graphics.Single().BusyPct != 79.2 || ReadProcesses().Count != 36)
            throw new InvalidOperationException("Incorrect graphics measurements.");
    }

    [Benchmark]
    public DeviceActivity ReadGraphics() => DeviceActivity.FromCounters(_empty, _empty, _engines, _empty);

    [Benchmark]
    public Dictionary<int, ProcessGpu> ReadProcesses() => ProcessGpu.Read(_engines, _devices);
}
