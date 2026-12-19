using System.Text;
using KeepPC.Monitor;

namespace KeepPC.Cli.Formatting;

internal static class NetworkFormatter
{
    internal static string Format(HistoryPoint point)
    {
        if (point.Devices.Traffic == null && point.NetworkProcesses.Count == 0 && point.TopNetwork.Count != 0)
            return $"  В этом замере доступен только рейтинг сети без разбивки по направлениям.{Environment.NewLine}" +
                Format(NetworkProcess.Measured(point.TopNetwork), point.Devices);
        return Format(point.NetworkProcesses, point.Devices);
    }

    private static string Value(double? bps) => bps?.ToString("0.#") ?? "н/д";

    private static string Rates(double? rx, double? tx, double? total) =>
        $"RX={Value(rx)} TX={Value(tx)} Σ={Value(total)} bit/s";

    internal static string Format(IReadOnlyList<NetworkProcess> rows, DeviceActivity? devices = null, NetworkAccounting? traffic = null)
    {
        var text = new StringBuilder();
        if (devices is { Network.Count: > 0 })
        {
            var external = devices.ExternalNetwork;
            text.AppendLine($"  Внешняя сеть {Rates(external.ReceiveBps, external.SendBps, external.TotalBps)}");
            foreach (var net in devices.Network)
                text.AppendLine($"  {net.Name} {Rates(net.ReceiveBps, net.SendBps, net.ReceiveBps + net.SendBps)}");
        }
        traffic ??= devices?.Traffic;
        if (traffic?.Limitation is { } note) text.AppendLine($"  {note}");
        void WriteProcess(string kind, NetworkProcess process)
        {
            var rate = Rates(process.Traffic?.ReceiveBitsPerSec, process.Traffic?.SendBitsPerSec, process.NetworkBitsPerSec);
            text.AppendLine($"  {kind} {process.Name} ({process.Pid}) {rate}");
        }
        foreach (var app in rows)
            if (app.Traffic?.IsRelay != true) WriteProcess(traffic == null ? "Процесс" : "Приложение", app);
        if (traffic?.Unattributed is { TotalBitsPerSec: > 0 } missing)
            text.AppendLine($"  Не распределено {Rates(missing.ReceiveBitsPerSec, missing.SendBitsPerSec, missing.TotalBitsPerSec)}");
        foreach (var relay in rows)
            if (relay.Traffic?.IsRelay == true) WriteProcess("Посредник", relay);
        return text.ToString();
    }
}
