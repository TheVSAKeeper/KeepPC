using CommunityToolkit.Mvvm.ComponentModel;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed record NetworkReading(string Name, int? Pid, double? Speed, NetworkTraffic? Traffic, double Divisor = 1)
{
    public string Value => Metric.Speed(Speed);
    public string Receive => Amount(Traffic?.ReceiveBitsPerSec / Divisor);
    public string Send => Amount(Traffic?.SendBitsPerSec / Divisor);
    public bool TotalOnly => Speed.HasValue && Traffic?.ReceiveBitsPerSec == null && Traffic?.SendBitsPerSec == null;
    public string Total => $"Всего {Value}";
    public string Hint => (Pid == null ? "Не удалось определить процесс" : $"{Name} · PID {Pid}") +
        $"\nПриём {Metric.Speed(Traffic?.ReceiveBitsPerSec)} · Отправка {Metric.Speed(Traffic?.SendBitsPerSec)}\n{Total}" + (Traffic?.Role switch
        {
            NetworkRole.AutomaticRelay => "\nПосредник определён автоматически.",
            NetworkRole.ManualRelay => "\nПосредник выбран вручную.",
            NetworkRole.ManualApplication => "\nПриложение выбрано вручную.",
            _ => ""
        });

    private static string Amount(double? rate) => rate switch
    {
        null => "–",
        > 0 and < 0.001 => $"<{0.001:0.000}",
        >= 100 => $"{rate:0.#}",
        _ => $"{rate:0.###}"
    };
}

public sealed class NetworkBreakdown : ObservableObject
{
    private readonly RankingRows<NetworkReading> _relays = [];
    private readonly RankingRows<NetworkReading> _additional = [];
    private readonly IReadOnlyList<Leader> _leaders;
    private IReadOnlyList<NetworkProcess> _processes = [];
    private bool _refreshDetails;
    private string? _notice;
    private NetworkReading? _unattributed;
    private string _unit = "";
    private double _divisor;
    public string Unit => _unit;
    public string? Notice => _notice;
    public NetworkReading? Unattributed => _unattributed;
    public IReadOnlyList<NetworkReading> Relays => _relays;
    public bool HasRelays => Relays.Count > 0;
    public bool HasDetails => _processes.Count > 0 || Unattributed != null;
    public bool HasAdditional { get; private set; }

    internal static (double Divisor, string Label) Scale(HistoryPoint point)
    {
        double largest = 0;
        void Include(NetworkTraffic? traffic) =>
            largest = Math.Max(largest, Math.Max(traffic?.ReceiveBitsPerSec ?? 0, traffic?.SendBitsPerSec ?? 0));
        Include(point.Devices.Traffic?.Unattributed);
        for (int i = 0; i < point.TopNetwork.Count; i++) Include(point.TopNetwork[i].Traffic);
        for (int i = 0; i < point.NetworkProcesses.Count; i++) Include(point.NetworkProcesses[i].Traffic);
        return Metric.SpeedUnit(largest);
    }

    internal NetworkBreakdown(HistoryPoint point, IReadOnlyList<Leader> leaders, (double Divisor, string Label) scale)
    {
        _leaders = leaders;
        Update(point, scale);
    }

    private NetworkReading From(NetworkProcess process) =>
        new(process.Name, process.Pid, process.NetworkBitsPerSec, process.Traffic, _divisor);

    internal void Update(HistoryPoint point, (double Divisor, string Label) scale)
    {
        _divisor = scale.Divisor;
        SetProperty(ref _unit, scale.Label, nameof(Unit));
        bool hadRelays = HasRelays, hadDetails = HasDetails;
        _processes = point.NetworkProcesses;
        SetProperty(ref _notice, point.NetworkNotice, nameof(Notice));
        SetProperty(ref _unattributed, point.Devices.Traffic?.Unattributed is { TotalBitsPerSec: > 0 } unknown
            ? new NetworkReading("Не распределено", null, unknown.TotalBitsPerSec, unknown, _divisor) : null, nameof(Unattributed));
        _relays.Update(_processes.Where(p => p.Traffic?.IsRelay == true).Select(From));
        if (hadRelays != HasRelays) OnPropertyChanged(nameof(HasRelays));
        if (hadDetails != HasDetails) OnPropertyChanged(nameof(HasDetails));
        bool more = _processes.Any(IsAdditional);
        if (more != HasAdditional)
        {
            HasAdditional = more;
            OnPropertyChanged(nameof(HasAdditional));
        }
        _refreshDetails = true;
        OnPropertyChanged(nameof(Additional));
    }

    private bool IsAdditional(NetworkProcess process)
    {
        if (process.Traffic?.IsRelay == true) return false;
        for (int i = 0; i < _leaders.Count; i++)
            if (_leaders[i].Pid == process.Pid) return false;
        return true;
    }

    public IReadOnlyList<NetworkReading> Additional
    {
        get
        {
            if (_refreshDetails)
            {
                _refreshDetails = false;
                _additional.Update(_processes.Where(IsAdditional).Select(From));
            }
            return _additional;
        }
    }
}
