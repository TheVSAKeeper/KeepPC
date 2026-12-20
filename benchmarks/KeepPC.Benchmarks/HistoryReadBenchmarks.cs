using BenchmarkDotNet.Attributes;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class HistoryReadBenchmarks
{
    [Params(60, 3600)]
    public int Samples { get; set; }

    private SampleHistory _history = null!;

    [GlobalSetup]
    public void Setup()
    {
        var clock = new HistoryClock();
        _history = new(MonitorFixture.Period, TimeSpan.FromHours(1), clock);
        var entries = MonitorFixture.Processes();
        for (int i = 0; i < Samples; i++)
        {
            clock.Seconds = i;
            _history.Append(MonitorFixture.Sample(i, entries));
        }
        if (Latest().Samples.Single().Sequence != Samples || Recent().Samples.Count != 2 || Peaks().Samples.Single().Sequence != 1 ||
            ByPid().Samples.Any(point => point.TopMemory.Single().Pid != 311))
            throw new InvalidOperationException("Unexpected history window.");
    }

    [Benchmark]
    public HistoryReport Latest() => _history.Read(new(0, 3, 0), latestOnly: true);

    [Benchmark]
    public HistoryReport Recent() => _history.Read(new(2, 3, 0));

    [Benchmark]
    public HistoryReport ByPid() => _history.Read(new(0, 3, 311));

    [Benchmark]
    public HistoryReport Peaks() => _history.ReadPeaks(new(0, 3, 0), CancellationToken.None);
}
