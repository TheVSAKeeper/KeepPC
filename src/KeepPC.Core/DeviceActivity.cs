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
    IReadOnlyDictionary<string, double>? Engines = null, double? MemoryMhz = null, int? FanRpm = null, double? PowerPct = null);

public sealed record DeviceActivity(IReadOnlyList<NetworkActivity> Network, IReadOnlyList<GraphicsActivity> Graphics)
{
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
        var totals = new Dictionary<(string Adapter, string Engine), double>();
        foreach (var (key, value) in engines)
        {
            int start = key.IndexOf("luid_", StringComparison.Ordinal);
            int end = key.IndexOf("_eng_", StringComparison.Ordinal);
            if (start < 0 || end <= start) continue;
            var id = (key[start..end], key[end..]);
            totals[id] = totals.GetValueOrDefault(id) + value;
        }

        var engineTypes = totals.Where(x => x.Key.Engine.Contains("_engtype_", StringComparison.Ordinal))
            .GroupBy(x => x.Key.Adapter).ToDictionary(adapter => adapter.Key, adapter =>
                adapter.GroupBy(x => x.Key.Engine[(x.Key.Engine.IndexOf("_engtype_", StringComparison.Ordinal) + 9)..])
                    .ToDictionary(g => g.Key, g => Math.Round(Math.Clamp(g.Max(x => x.Value), 0, 100), 1)));
        var busiest = totals.GroupBy(x => x.Key.Adapter).ToDictionary(g => g.Key, g => g.Max(x => x.Value));
        var graphics = memory.Keys.Union(busiest.Keys).Order().Select(id => new GraphicsActivity(id,
            busiest.TryGetValue(id, out var busy) ? Math.Round(Math.Clamp(busy, 0, 100), 1) : null,
            memory.TryGetValue(id, out var bytes) ? Math.Round(bytes / 1048576d, 1) : null,
            Engines: engineTypes.GetValueOrDefault(id))).ToArray();
        return new DeviceActivity(network, graphics);
    }
}
