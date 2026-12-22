using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace KeepPC.Benchmarks.Probes;

// Event delivery can lag several sampling periods. Use the event timestamp, never the reader's clock.
internal sealed class RuntimeMemory
{
    internal readonly record struct Sample(DateTime At, long AllocatedBytes, long ManagedBytes,
        long CommittedBytes, ProbeTimeline.Collection? FullCollection);
    internal readonly record struct CollectionEvent(DateTime AtUtc, ProbeTimeline.Collection FullCollection);

    private readonly Dictionary<string, long> _counters = [];
    private readonly HashSet<int> _heaps = [];
    private long _allocated, _size, _fragmented;
    private int? _fullIndex;
    private ProbeTimeline.Collection? _lastFull;

    internal List<Sample> Samples { get; } = [];
    internal List<CollectionEvent> Collections { get; } = [];

    internal static Task<EventPipeSession> StartAsync(int processId)
    {
        var counters = new EventPipeProvider("System.Runtime", EventLevel.Informational, -1,
            new Dictionary<string, string> { ["EventCounterIntervalSec"] = "1" });
        var gc = new EventPipeProvider(ClrTraceEventParser.ProviderName, EventLevel.Informational,
            (long)ClrTraceEventParser.Keywords.GC);
        var config = new EventPipeSessionConfiguration([gc, counters], requestRundown: false, requestStackwalk: false);
        return new DiagnosticsClient(processId).StartEventPipeSessionAsync(config, CancellationToken.None);
    }

    internal void Subscribe(EventPipeEventSource stream)
    {
        stream.Clr.GCPerHeapHistory += history =>
        {
            ProbeRun.Require(history.VersionRecognized && history.NumGenerations == (int)Gens.MaxGenCount &&
                _heaps.Add(history.HeapIndex), "Не удалось сопоставить поколения кучи .NET.");
            for (int i = 0; i < history.NumGenerations; i++)
            {
                var generation = history.GenData((Gens)i);
                ProbeRun.Require(generation.SizeAfter == generation.ObjSizeAfter + generation.Fragmentation,
                    "Сумма размеров объектов и свободных промежутков не совпала с размером поколения.");
                _size += generation.SizeAfter;
                _fragmented += generation.Fragmentation;
            }
        };
        stream.Clr.GCStop += stop => _fullIndex = stop.Depth == 2 ? stop.Count : null;
        stream.Clr.GCHeapStats += heap =>
        {
            if (_fullIndex is int index)
            {
                ProbeRun.Require(_heaps.Count != 0 && heap.TotalHeapSize == _size,
                    "Не совпали размеры кучи после полной сборки.");
                _lastFull = new(index, _size, _fragmented);
                Collections.Add(new(heap.TimeStamp.ToUniversalTime(), _lastFull.Value));
            }
            _heaps.Clear();
            _size = _fragmented = 0;
            _fullIndex = null;
        };
        stream.Dynamic.All += Counter;
    }

    private void Counter(TraceEvent data)
    {
        if (data.ProviderName != "System.Runtime" || data.EventName != "EventCounters" ||
            data.PayloadValue(0) is not IDictionary<string, object> outer ||
            outer["Payload"] is not IDictionary<string, object> item ||
            item["Name"] is not string name || name is not ("gc-heap-size" or "gc-committed" or "alloc-rate")) return;

        bool increment = name == "alloc-rate";
        var value = Convert.ToDouble(item[increment ? "Increment" : "Mean"], System.Globalization.CultureInfo.InvariantCulture);
        ProbeRun.Require((string)item["DisplayUnits"] == (increment ? "B" : "MB") && double.IsFinite(value) && value >= 0,
            "Неизвестная единица или недопустимое значение счётчика .NET.");
        _counters.Add(name, checked((long)Math.Round(value * (increment ? 1 : 1_000_000))));
        if (_counters.Count != 3) return;
        _allocated += _counters["alloc-rate"];
        Samples.Add(new(data.TimeStamp.ToUniversalTime(), _allocated, _counters["gc-heap-size"],
            _counters["gc-committed"], _lastFull));
        _counters.Clear();
    }
}
