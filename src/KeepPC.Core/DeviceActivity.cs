namespace KeepPC.Core;

public sealed record NetworkActivity(string Name, double? ReceiveBps, double? SendBps, bool? Connected = null);
public sealed record GraphicsActivity(string Id, double? BusyPct, double? DedicatedMb,
    string? Name = null, double? TemperatureC = null, bool? Hardware = null);

public sealed record DeviceActivity(IReadOnlyList<NetworkActivity> Network, IReadOnlyList<GraphicsActivity> Graphics)
{
    public static DeviceActivity FromCounters(IReadOnlyDictionary<string, double> received,
        IReadOnlyDictionary<string, double> sent, IReadOnlyDictionary<string, double> engines,
        IReadOnlyDictionary<string, double> memory)
    {
        var network = received.Keys.Union(sent.Keys).Order().Select(name => new NetworkActivity(name,
            received.TryGetValue(name, out var rx) ? rx * 8 : null,
            sent.TryGetValue(name, out var tx) ? tx * 8 : null)).ToArray();

        // PDH splits each engine by process. Concurrent engines can work in parallel.
        var totals = new Dictionary<(string Adapter, string Engine), double>();
        foreach (var (key, value) in engines)
        {
            int start = key.IndexOf("luid_", StringComparison.Ordinal);
            int end = key.IndexOf("_eng_", StringComparison.Ordinal);
            if (start < 0 || end <= start) continue;
            var id = (key[start..end], key[end..]);
            totals[id] = totals.GetValueOrDefault(id) + value;
        }

        var busiest = totals.GroupBy(x => x.Key.Adapter).ToDictionary(g => g.Key, g => g.Max(x => x.Value));
        var graphics = memory.Keys.Union(busiest.Keys).Order().Select(id => new GraphicsActivity(id,
            busiest.TryGetValue(id, out var busy) ? Math.Round(Math.Clamp(busy, 0, 100), 1) : null,
            memory.TryGetValue(id, out var bytes) ? Math.Round(bytes / 1048576d, 1) : null)).ToArray();
        return new DeviceActivity(network, graphics);
    }
}
