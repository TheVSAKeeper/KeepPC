using System.Runtime.InteropServices;

namespace KeepPC.Core;

public sealed record NetworkActivity(string Name, double? ReceiveBps, double? SendBps, bool? Connected = null,
    long? LinkBps = null, string? ConnectionType = null, string? LocalAddress = null)
{
    public bool? External { get; init; }
}

public readonly record struct NetworkTotals(double? ReceiveBps, double? SendBps)
{
    public double? TotalBps => ReceiveBps + SendBps;
}

public sealed record GraphicsActivity(string Id, double? BusyPct, double? DedicatedMb,
    string? Name = null, double? TemperatureC = null, bool? Hardware = null, double? SharedMb = null,
    IReadOnlyDictionary<string, double>? Engines = null, double? MemoryMhz = null, int? FanRpm = null, double? PowerPct = null)
{
    public GraphicsLimits? Limits { get; init; }
}

public sealed record GraphicsLimits(double? DedicatedMb, double? SharedMb, double? TemperatureC, int? FanRpm);

public sealed record DeviceActivity(IReadOnlyList<NetworkActivity> Network, IReadOnlyList<GraphicsActivity> Graphics)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SensorFrame? Sensors { get; init; }
    public NetworkAccounting? Traffic { get; init; }

    public NetworkTotals ExternalNetwork
    {
        get
        {
            double? received = 0, sent = 0;
            bool found = false;
            for (int i = 0; i < Network.Count; i++)
            {
                var adapter = Network[i];
                if (adapter.External != true || adapter.Connected == false) continue;
                if (adapter.Connected == null) return default;
                found = true;
                received += adapter.ReceiveBps;
                sent += adapter.SendBps;
            }
            return found ? new(received, sent) : default;
        }
    }

    public static DeviceActivity FromCounters(IReadOnlyDictionary<string, double> received,
        IReadOnlyDictionary<string, double> sent, IReadOnlyDictionary<string, double> engines,
        IReadOnlyDictionary<string, double> memory)
    {
        var network = received.Keys.Union(sent.Keys).Order().Select(name => new NetworkActivity(name,
            received.TryGetValue(name, out var rx) ? rx * 8 : null,
            sent.TryGetValue(name, out var tx) ? tx * 8 : null)).ToArray();

        // PDH splits each engine by process. Concurrent engines can work in parallel.
        var totals = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var adapters = totals.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var (key, value) in engines)
        {
            int start = key.IndexOf("luid_", StringComparison.Ordinal);
            int end = key.IndexOf("_eng_", StringComparison.Ordinal);
            if (start < 0 || end <= start) continue;
            var adapter = CollectionsMarshal.GetValueRefOrAddDefault(adapters, key.AsSpan(start, end - start), out _)
                ??= new(StringComparer.Ordinal);
            CollectionsMarshal.GetValueRefOrAddDefault(adapter.GetAlternateLookup<ReadOnlySpan<char>>(), key.AsSpan(end), out _) += value;
        }

        var graphics = memory.Keys.Union(totals.Keys).Order().Select(id =>
        {
            double? busiest = null;
            Dictionary<string, double>? types = null;
            if (totals.TryGetValue(id, out var adapter))
            {
                foreach (var (engine, value) in adapter)
                {
                    var busy = Math.Round(Math.Clamp(value, 0, 100), 1);
                    if (busiest == null || busy.CompareTo(busiest.Value) > 0) busiest = busy;
                    int type = engine.IndexOf("_engtype_", StringComparison.Ordinal);
                    if (type < 0) continue;
                    types ??= new(StringComparer.Ordinal);
                    var name = engine[(type + 9)..];
                    if (!types.TryGetValue(name, out var peak) || busy.CompareTo(peak) > 0) types[name] = busy;
                }
            }
            return new GraphicsActivity(id, busiest,
                memory.TryGetValue(id, out var bytes) ? Math.Round(bytes / 1048576d, 1) : null, Engines: types);
        }).ToArray();
        return new DeviceActivity(network, graphics);
    }
}
