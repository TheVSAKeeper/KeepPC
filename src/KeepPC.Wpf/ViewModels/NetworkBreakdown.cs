using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed record NetworkReading(string Name, int? Pid, double? Speed, NetworkTraffic? Traffic)
{
    public string Value => Metric.Speed(Speed);
    public string Receive => $"Приём {Metric.Speed(Traffic?.ReceiveBitsPerSec)}";
    public string Send => $"Отправка {Metric.Speed(Traffic?.SendBitsPerSec)}";
    public bool Relay => Traffic?.IsRelay == true;
    public string Hint => Pid == null ? $"Не удалось определить процесс. {Receive} · {Send}" :
        $"{Name} · PID {Pid}\n{Receive} · {Send}" + (Traffic?.Role switch
        {
            NetworkRole.AutomaticRelay => "\nПосредник определён автоматически.",
            NetworkRole.ManualRelay => "\nПосредник выбран вручную.",
            NetworkRole.ManualApplication => "\nПриложение выбрано вручную.",
            _ => ""
        });

    internal static NetworkReading From(NetworkProcess process) =>
        new(process.Name, process.Pid, process.NetworkBitsPerSec, process.Traffic);
}

public sealed class NetworkBreakdown
{
    private readonly IReadOnlyList<NetworkProcess> _processes;
    public string? Notice { get; }
    public NetworkReading? Unattributed { get; }
    public IReadOnlyList<NetworkReading> Relays { get; }
    public bool HasRelays => Relays.Count > 0;
    public bool HasDetails => _processes.Count > 0 || Unattributed != null;

    internal static string? Limitation(HistoryPoint point) =>
        point.IsRestored ? "После обновления сохранены только общие показатели." :
        point.Devices.Traffic == null ? "Для подробного учёта сети обновите и перезапустите сборщик KeepPC." :
        point.Devices.Traffic.Limitation;

    internal NetworkBreakdown(HistoryPoint point)
    {
        _processes = point.NetworkProcesses;
        Notice = Limitation(point);
        if (point.Devices.Traffic?.Unattributed is { TotalBitsPerSec: > 0 } unknown)
            Unattributed = new("Не распределено", null, unknown.TotalBitsPerSec, unknown);
        Relays = _processes.Where(p => p.Traffic?.IsRelay == true).Select(NetworkReading.From).ToArray();
    }

    public IEnumerable<NetworkReading> Details
    {
        get
        {
            foreach (var process in _processes)
                if (process.Traffic?.IsRelay != true) yield return NetworkReading.From(process);
            if (Unattributed != null) yield return Unattributed;
            foreach (var relay in Relays) yield return relay;
        }
    }
}
