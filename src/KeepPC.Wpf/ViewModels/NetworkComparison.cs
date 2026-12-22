using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed record NetworkComparison(NetworkTotals Physical, NetworkTotals Applications, string? Notice)
{
    public string PhysicalReceive => Metric.Speed(Physical.ReceiveBps);
    public string PhysicalSend => Metric.Speed(Physical.SendBps);
    public string ApplicationsReceive => Metric.Speed(Applications.ReceiveBps);
    public string ApplicationsSend => Metric.Speed(Applications.SendBps);

    internal static NetworkComparison From(HistoryPoint point)
    {
        var physical = point.Devices.ExternalNetwork;
        if (point.NetworkNotice is { } notice) return new(physical, default, notice);
        double? receive = 0, send = 0;
        for (int i = 0; i < point.NetworkProcesses.Count; i++)
        {
            var traffic = point.NetworkProcesses[i].Traffic;
            if (traffic?.IsRelay == true) continue;
            receive += traffic?.ReceiveBitsPerSec;
            send += traffic?.SendBitsPerSec;
        }
        return new(physical, new(receive, send), null);
    }
}
