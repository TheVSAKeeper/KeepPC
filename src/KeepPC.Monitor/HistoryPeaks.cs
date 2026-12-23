using KeepPC.Core;

namespace KeepPC.Monitor;

internal sealed class HistoryPeaks
{
    private sealed class Maximum(string metric)
    {
        private double? _value;
        internal int Index { get; private set; } = -1;
        internal string Metric => metric;

        internal void Include(int index, double? value)
        {
            if (Nullable.Compare(value, _value) <= 0) return;
            _value = value;
            Index = index;
        }
    }

    private readonly Maximum _cpu = new("CPU");
    private readonly Maximum _ram = new("RAM");
    private readonly Maximum _processCpu = new("ProcessCPU");
    private readonly Maximum _processIo = new("ProcessIO");
    private readonly Maximum _diskRead = new("DiskRead");
    private readonly Maximum _gpu = new("GPU");
    private readonly Maximum _receive = new("NetworkReceive");
    private readonly Maximum _send = new("NetworkSend");
    private readonly Maximum _network = new("Network");
    private readonly Maximum _processNetwork = new("ProcessNetwork");
    private readonly Maximum _processReceive = new("ProcessNetworkReceive");
    private readonly Maximum _processSend = new("ProcessNetworkSend");
    private readonly Maximum _relay = new("RelayNetwork");
    private readonly Maximum _diskWrite = new("DiskWrite");

    internal void Add(int index, HistoryPoint point, ProcessBatch? rows = null, int pid = 0)
    {
        _cpu.Include(index, point.Cpu.ProcessorTimePct);
        _ram.Include(index, point.Memory.UsedGb);
        for (int i = 0; i < point.PhysicalDisks.Count; i++)
        {
            var disk = point.PhysicalDisks[i];
            _diskRead.Include(index, disk.ReadMbPerSec);
            _diskWrite.Include(index, disk.WriteMbPerSec);
        }
        for (int i = 0; i < point.Devices.Graphics.Count; i++)
            _gpu.Include(index, point.Devices.Graphics[i].BusyPct);
        var network = point.Devices.ExternalNetwork;
        _receive.Include(index, network.ReceiveBps);
        _send.Include(index, network.SendBps);
        _network.Include(index, network.TotalBps);

        if (rows == null)
        {
            if (point.TopCpu.Count > 0) _processCpu.Include(index, point.TopCpu[0].CpuRate);
            if (point.TopIo.Count > 0) _processIo.Include(index, point.TopIo[0].IoRate);
            if (point.TopNetwork.Count > 0) _processNetwork.Include(index, point.TopNetwork[0].NetworkBitsPerSec);
            foreach (var process in point.NetworkProcesses)
                IncludeTraffic(index, process.NetworkBitsPerSec, process.Traffic);
            return;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            ref readonly var row = ref rows[i].Measurements;
            if (pid != 0 && row.Identity.Pid != pid) continue;
            _processCpu.Include(index, Diagnostics.RankedCpu(row.Identity.Pid, row.CpuRate));
            _processIo.Include(index, row.IoRate);
            _processNetwork.Include(index, row.ApplicationNetwork);
            if (pid != 0 || row.HasNetworkActivity) IncludeTraffic(index, row.Network, row.Traffic);
            if (pid != 0) break;
        }
    }

    private void IncludeTraffic(int index, double? total, NetworkTraffic? traffic)
    {
        if (traffic?.IsRelay == true) _relay.Include(index, total);
        else
        {
            _processReceive.Include(index, traffic?.ReceiveBitsPerSec);
            _processSend.Include(index, traffic?.SendBitsPerSec);
        }
    }

    internal HistoryPoint[] Select(Func<int, HistoryPoint> read)
    {
        Maximum[] metrics = [_cpu, _ram, _processCpu, _processIo, _diskRead, _gpu, _receive, _send,
            _network, _processNetwork, _processReceive, _processSend, _relay, _diskWrite];
        return metrics.Where(m => m.Index >= 0).GroupBy(m => m.Index).OrderBy(g => g.Key)
            .Select(g => read(g.Key) with { PeakMetrics = g.Select(m => m.Metric).ToArray() }).ToArray();
    }
}
