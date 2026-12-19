using KeepPC.Core;

namespace KeepPC.Monitor;

internal sealed class ProcessRankings(HistoryQuery query)
{
    private readonly PriorityQueue<int, (double Value, int ReverseIndex)> _top = new();
    private ProcessLiveEntry?[] _restored = [];

    internal HistoryPoint Read(HistoryPoint point, StoredProcess[] rows,
        IReadOnlyList<ProcessLiveEntry>? live, bool fullLatestMemory)
    {
        if (query.Pid != 0)
        {
            int index = 0;
            while (index < rows.Length && rows[index].Pid != query.Pid) index++;
            rows = index < rows.Length ? [rows[index]] : [];
            live = null;
        }
        if (live == null)
        {
            if (_restored.Length < rows.Length) _restored = new ProcessLiveEntry?[rows.Length];
            else Array.Clear(_restored);
        }

        ProcessLiveEntry[] Top(Func<StoredProcess, double?> measure)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                if (measure(rows[i]) is not double value) continue;
                if (_top.Count < query.Top) _top.Enqueue(i, (value, -i));
                else _top.EnqueueDequeue(i, (value, -i));
            }
            if (_top.Count == 0) return [];
            var result = new ProcessLiveEntry[_top.Count];
            while (_top.TryDequeue(out int index, out _))
                result[_top.Count] = live != null ? live[index] : _restored[index] ??= rows[index].Restore();
            return result;
        }

        var graphics = new Dictionary<string, ProcessLiveEntry[]>(point.Devices.Graphics.Count);
        foreach (var adapter in point.Devices.Graphics)
        {
            if (adapter.Hardware == false) continue;
            graphics.Add(adapter.Id, Top(row => row.Gpu?.Adapters.TryGetValue(adapter.Id, out double value) == true && value > 0
                ? value : null));
        }

        return point with
        {
            TopCpu = Top(static row => row.CpuRate),
            TopIo = Top(static row => row.IoRate),
            TopMemory = fullLatestMemory && live != null
                ? live.OrderByDescending(p => p.PrivateMemoryMb).ToArray()
                : Top(static row => row.PrivateMemoryMb),
            Anomalies = Diagnostics.EvaluateAnomalies(point.Cpu, point.Memory, [], point.PhysicalDisks, rows),
            TopDisk = Top(static row => row.Disk),
            TopNetwork = Top(static row => row.Traffic?.IsRelay == true ? null : row.Network),
            NetworkProcesses = NetworkProcesses(rows, query.Pid != 0),
            TopGraphics = graphics
        };
    }

    private static NetworkProcess[] NetworkProcesses(StoredProcess[] rows, bool includeIdle)
    {
        List<NetworkProcess>? active = null;
        foreach (ref readonly var row in rows.AsSpan())
        {
            if (!includeIdle && row.Network is not > 0 && row.Traffic?.IsRelay != true) continue;
            var process = new NetworkProcess(row.Pid, row.Name, row.StartedAtUtc, row.Network, row.Traffic);
            if (rows.Length == 1) return [process];
            (active ??= []).Add(process);
        }
        if (active == null) return [];
        active.Sort(static (a, b) => a.NetworkBitsPerSec == b.NetworkBitsPerSec
            ? a.Pid.CompareTo(b.Pid) : Nullable.Compare(b.NetworkBitsPerSec, a.NetworkBitsPerSec));
        return active.ToArray();
    }
}
