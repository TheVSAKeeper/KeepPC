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

        ProcessLiveEntry[] Top(Func<int, double?> measure)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                if (measure(i) is not double value) continue;
                if (_top.Count < query.Top) _top.Enqueue(i, (value, -i));
                else _top.EnqueueDequeue(i, (value, -i));
            }
            var result = new ProcessLiveEntry[_top.Count];
            while (_top.TryDequeue(out int index, out _))
                result[_top.Count] = live != null ? live[index] : _restored[index] ??= rows[index].Restore();
            return result;
        }

        return point with
        {
            TopCpu = Top(i => rows[i].CpuRate),
            TopIo = Top(i => rows[i].IoRate),
            TopMemory = fullLatestMemory && live != null
                ? live.OrderByDescending(p => p.PrivateMemoryMb).ToArray()
                : Top(i => rows[i].PrivateMemoryMb),
            Anomalies = Diagnostics.EvaluateAnomalies(point.Cpu, point.Memory, [], point.PhysicalDisks, rows),
            TopDisk = Top(i => rows[i].Disk),
            TopNetwork = Top(i => rows[i].Network),
            TopGraphics = point.Devices.Graphics.Where(g => g.Hardware != false).ToDictionary(g => g.Id,
                g => Top(i => rows[i].Gpu?.Adapters.TryGetValue(g.Id, out double value) == true && value > 0 ? value : null))
        };
    }
}
