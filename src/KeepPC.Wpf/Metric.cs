using KeepPC.Monitor;

namespace KeepPC.Wpf;

internal enum ResourceKind
{
    None = 0,
    Cpu = 1,
    Memory = 2,
    Graphics = 3,
    Disk = 4,
    Network = 5
}

internal sealed record Metric(string Key, string Title, ResourceKind Kind, Func<HistoryPoint, double?> Read,
    Func<HistoryPoint, double?>? Send = null, string? Subtitle = null)
{
    internal string CardGroup => Kind == ResourceKind.Network ? "Receive" : Kind.ToString();
    internal bool IsExternalNetwork => Key == "external-network";
    internal string? AdapterName => Send != null && !IsExternalNetwork ? Key[3..] : null;
    internal string BrushKey => Themes.ChartPalette.For(Kind);
    internal ProcessMetric ProcessMeasure => Kind switch
    {
        ResourceKind.Graphics => ProcessMetric.Gpu,
        ResourceKind.Memory => ProcessMetric.Private,
        ResourceKind.Disk => ProcessMetric.Disk,
        ResourceKind.Network => ProcessMetric.Network,
        _ => ProcessMetric.Cpu
    };

    internal static string Number(double? value) => value?.ToString("0.0") ?? "–";
    internal static (double Divisor, string Label) SpeedUnit(double bps) => bps switch
    {
        >= 1e9 => (1e9, "Гбит/с"),
        >= 1e6 => (1e6, "Мбит/с"),
        >= 1e3 => (1e3, "кбит/с"),
        _ => (1, "бит/с")
    };

    internal static string Speed(double? bps)
    {
        if (bps == null) return "–";
        var (divisor, label) = SpeedUnit(bps.Value);
        return $"{bps / divisor:0.0} {label}";
    }

    internal string Value(HistoryPoint p) => Send != null ? Speed(Read(p)) :
        Read(p) is double value ? $"{value:0.0} %" : "–";

    internal static IEnumerable<Metric> Available(HistoryPoint latest)
    {
        yield return new("cpu", "Процессор", ResourceKind.Cpu, p => p.Cpu.ProcessorTimePct);
        yield return new("ram", "Память", ResourceKind.Memory, p => p.Memory.TotalGb > 0 ? 100 * p.Memory.UsedGb / p.Memory.TotalGb : null);

        int index = 0;
        foreach (var adapter in latest.Devices.Graphics.Where(g => g.Hardware != false))
        {
            var id = adapter.Id;
            yield return new(id, $"Графика {index++}", ResourceKind.Graphics,
                p => p.Devices.Graphics.FirstOrDefault(g => g.Id == id)?.BusyPct, Subtitle: adapter.Name);
        }

        foreach (var disk in latest.PhysicalDisks)
        {
            var name = disk.Name;
            var kind = (disk.MediaType, disk.BusType) switch
            {
                (not null, not null) => $"{disk.MediaType} ({disk.BusType})",
                _ => disk.MediaType ?? disk.BusType
            };
            yield return new("disk" + name, "Диск " + name, ResourceKind.Disk,
                p => p.PhysicalDisks.FirstOrDefault(d => d.Name == name)?.ActivePct, Subtitle: kind);
        }

        if (latest.Devices.Network.Any(n => n.External == true))
            yield return new("external-network", "Внешняя сеть", ResourceKind.Network,
                p => p.Devices.ExternalNetwork.ReceiveBps, p => p.Devices.ExternalNetwork.SendBps,
                "Физические адаптеры");
        foreach (var net in latest.Devices.Network.Where(n => n.Connected != false))
        {
            string name = net.Name;
            string title = net.External == false ? name :
                name.Contains("Ethernet") ? "Ethernet" : name.Contains("Wi-Fi") ? "Wi-Fi" : name;
            yield return new("net" + name, title, ResourceKind.Network,
                p => p.Devices.Network.FirstOrDefault(n => n.Name == name)?.ReceiveBps, p => p.Devices.Network.FirstOrDefault(n => n.Name == name)?.SendBps);
        }
    }
}
