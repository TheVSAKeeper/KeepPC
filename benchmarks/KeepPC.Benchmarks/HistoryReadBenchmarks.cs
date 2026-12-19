using BenchmarkDotNet.Attributes;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

internal sealed class HistoryClock : TimeProvider
{
    public int Seconds { get; set; }
    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => Seconds;
}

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
        var period = TimeSpan.FromSeconds(1);
        _history = new(period, TimeSpan.FromHours(1), clock);
        var entries = HistoryPackingBenchmarks.Entries();
        for (int i = 0; i < Samples; i++)
        {
            clock.Seconds = i;
            _history.Append(new(DateTimeOffset.UnixEpoch.AddSeconds(i), period, new(20, 25, 4900, 32),
                new(64, 32, 32, 80, 35, null, null), [], entries, null, null));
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
