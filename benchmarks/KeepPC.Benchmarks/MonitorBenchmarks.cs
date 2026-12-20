using BenchmarkDotNet.Attributes;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;

namespace KeepPC.Benchmarks;

[MemoryDiagnoser]
public class MonitorBenchmarks
{
    private sealed class Clipboard : IClipboardService
    {
        public string? Text { get; set; }
        public bool TrySetText(string? text) => (Text = text) != null;
    }

    private readonly Dictionary<string, double> _counters = Enumerable.Range(0, 32)
        .ToDictionary(i => $"0,{i}", i => 3.5 * i);
    private readonly ProcessLiveEntry[] _entries = Enumerable.Range(1, 300)
        .Select(i => MonitorFixture.Process(i, $"app-{i % 120}", i / 1000d) with { StartedAtUtc = null }).ToArray();
    private readonly SampleHistory _history = new(MonitorFixture.Period, TimeSpan.FromMinutes(15), TimeProvider.System);
    private readonly ProcessesViewModel _processes = new();
    private readonly ProcessesViewModel _flat = new() { Grouped = false };
    private ProcessLiveEntry[] _withExtra = [];
    private bool _insert;
    private readonly HashSet<int> _windows = [1, 2, 3];
    private readonly DashboardViewModel _dashboard = new(new Clipboard(), new());
    private HistoryReport _report = null!;

    [GlobalSetup]
    public void Setup()
    {
        var cpu = MonitorFixture.Cpu with { Processors = CpuSummary.ReadProcessors(_counters) };
        for (int i = 0; i < 60; i++)
            _history.Append(MonitorFixture.Sample(i, _entries, cpu));
        _report = RankHistory();
        _withExtra = [new ProcessLiveEntry(301, 0, "a", "", true, 0, 0, 0, 0, 0, 0, 0, 0, 0), .. _entries];
        if (PrepareCharts().Values.Count == 0 || GroupProcesses() == 0)
            throw new InvalidOperationException("Empty benchmark fixture.");
    }

    [Benchmark]
    public ProcessorLoad[] ParseProcessorCounters() => CpuSummary.ReadProcessors(_counters);

    [Benchmark]
    public HistoryReport RankHistory() => _history.Read(new HistoryQuery(0, 3, 0));

    [Benchmark]
    public int GroupProcesses()
    {
        _processes.Display(_entries, _report.Samples[^1], _windows);
        return _processes.Rows.Count;
    }

    [Benchmark]
    public int ChangeProcessList()
    {
        _insert = !_insert;
        _flat.Display(_insert ? _withExtra : _entries, _report.Samples[^1], _windows);
        return _flat.Rows.Count;
    }

    [Benchmark]
    public ChartSeries PrepareCharts()
    {
        _dashboard.Reset();
        _dashboard.Display(_report);
        return _dashboard.Chart!;
    }
}
