using CommunityToolkit.Mvvm.ComponentModel;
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

public sealed class NetworkBreakdown : ObservableObject
{
    private readonly RankingRows<NetworkReading> _relays = [];
    private readonly RankingRows<NetworkReading> _details = [];
    private IReadOnlyList<NetworkProcess> _processes = [];
    private bool _refreshDetails;
    private string? _notice;
    private NetworkReading? _unattributed;
    public string? Notice => _notice;
    public NetworkReading? Unattributed => _unattributed;
    public IReadOnlyList<NetworkReading> Relays => _relays;
    public bool HasRelays => Relays.Count > 0;
    public bool HasDetails => _processes.Count > 0 || Unattributed != null;

    internal static string? Limitation(HistoryPoint point) =>
        point.IsRestored ? "После обновления сохранены только общие показатели." :
        point.Devices.Traffic == null ? "Для подробного учёта сети обновите и перезапустите сборщик KeepPC." :
        point.Devices.Traffic.Limitation;

    internal NetworkBreakdown(HistoryPoint point) => Update(point);

    internal void Update(HistoryPoint point)
    {
        bool hadRelays = HasRelays, hadDetails = HasDetails;
        _processes = point.NetworkProcesses;
        SetProperty(ref _notice, Limitation(point), nameof(Notice));
        SetProperty(ref _unattributed, point.Devices.Traffic?.Unattributed is { TotalBitsPerSec: > 0 } unknown
            ? new NetworkReading("Не распределено", null, unknown.TotalBitsPerSec, unknown) : null, nameof(Unattributed));
        _relays.Update(_processes.Where(p => p.Traffic?.IsRelay == true).Select(NetworkReading.From));
        if (hadRelays != HasRelays) OnPropertyChanged(nameof(HasRelays));
        if (hadDetails != HasDetails) OnPropertyChanged(nameof(HasDetails));
        _refreshDetails = true;
        OnPropertyChanged(nameof(Details));
    }

    private IEnumerable<NetworkReading> Readings()
    {
        foreach (var process in _processes)
            if (process.Traffic?.IsRelay != true) yield return NetworkReading.From(process);
        if (Unattributed != null) yield return Unattributed;
        foreach (var relay in Relays) yield return relay;
    }

    public IReadOnlyList<NetworkReading> Details
    {
        get
        {
            if (_refreshDetails)
            {
                _refreshDetails = false;
                _details.Update(Readings());
            }
            return _details;
        }
    }
}
