using CommunityToolkit.Mvvm.ComponentModel;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed record NetworkReading(string Name, int? Pid, double? Speed, NetworkTraffic? Traffic, double Divisor = 1)
{
    public ProcessLiveEntry? Entry { get; init; }
    public bool IsRelay => Traffic?.IsRelay == true;
    public bool Divider { get; init; }
    private string Value => Metric.Speed(Speed);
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
        0 => "0",
        > 0 and < 0.1 => $"<{0.1:0.0}",
        _ => $"{rate:0.0}"
    };
}

public sealed class NetworkBreakdown : ObservableObject
{
    private readonly RankingRows<NetworkReading> _rows = [];
    private readonly IReadOnlyList<Leader> _leaders;
    private IReadOnlyList<NetworkProcess> _processes = [];
    private string? _notice;
    private string _unit = "";
    private double _divisor;
    private int _limit;
    private int _more;
    private bool _expanded;
    private bool _activeRelay;

    public IReadOnlyList<NetworkReading> Rows => _rows;
    public string Unit => _unit;
    public bool HasDirections => _unit.Length != 0;
    public string? Notice => _notice;
    public NetworkReading? Unattributed { get; private set; }
    public bool HasDetails => _rows.Count != 0;
    public bool HasAdditional => _more > 0;
    public string ToggleText => Expanded ? "Скрыть" : $"Ещё {_more}";

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (!SetProperty(ref _expanded, value && HasAdditional)) return;
            OnPropertyChanged(nameof(ToggleText));
            _rows.Update(VisibleRows());
        }
    }

    internal static (double Divisor, string Label) Scale(HistoryPoint point)
    {
        double? largest = null;
        void Include(NetworkTraffic? traffic)
        {
            if (traffic?.ReceiveBitsPerSec is double receive) largest = Math.Max(largest ?? 0, receive);
            if (traffic?.SendBitsPerSec is double send) largest = Math.Max(largest ?? 0, send);
        }
        Include(point.Devices.Traffic?.Unattributed);
        for (int i = 0; i < point.TopNetwork.Count; i++) Include(point.TopNetwork[i].Traffic);
        for (int i = 0; i < point.NetworkProcesses.Count; i++) Include(point.NetworkProcesses[i].Traffic);
        return largest.HasValue ? Metric.SpeedUnit(largest.Value) : (1, "");
    }

    internal NetworkBreakdown(IReadOnlyList<Leader> leaders) => _leaders = leaders;

    internal void Update(HistoryPoint point, (double Divisor, string Label) scale, int limit)
    {
        _limit = limit;
        _divisor = scale.Divisor;
        if (SetProperty(ref _unit, scale.Label, nameof(Unit))) OnPropertyChanged(nameof(HasDirections));
        SetProperty(ref _notice, point.NetworkNotice, nameof(Notice));
        Unattributed = point.Devices.Traffic?.Unattributed is { TotalBitsPerSec: > 0 } unknown
            ? new NetworkReading("Не распределено", null, unknown.TotalBitsPerSec, unknown, _divisor) : null;

        _processes = point.NetworkProcesses;
        _activeRelay = false;
        int count = _leaders.Count + (Unattributed == null ? 0 : 1);
        for (int i = 0; i < _processes.Count; i++)
        {
            var process = _processes[i];
            if (process.Traffic?.IsRelay == true)
            {
                _activeRelay |= process.NetworkBitsPerSec > 0;
                count++;
            }
            else if (!IsLeader(process.Pid)) count++;
        }
        bool more = HasAdditional;
        if (SetProperty(ref _more, Math.Max(0, count - limit), nameof(ToggleText)) && more != HasAdditional)
            OnPropertyChanged(nameof(HasAdditional));
        if (!HasAdditional && Expanded) Expanded = false;
        else _rows.Update(VisibleRows());
    }

    private bool IsLeader(int pid)
    {
        for (int i = 0; i < _leaders.Count; i++)
            if (_leaders[i].Pid == pid) return true;
        return false;
    }

    private IEnumerable<NetworkReading> VisibleRows()
    {
        int count = 0;
        int apps = _activeRelay && _limit > 1 ? _limit - 1 : _limit;
        for (int i = 0; i < _leaders.Count && (Expanded || count < apps); i++)
        {
            yield return _leaders[i].Reading!;
            count++;
        }
        for (int i = 0; i < _processes.Count && (Expanded || count < apps); i++)
        {
            var process = _processes[i];
            if (process.Traffic?.IsRelay == true || IsLeader(process.Pid)) continue;
            yield return From(process);
            count++;
        }
        if (Unattributed != null && (Expanded || count < apps))
        {
            yield return Unattributed;
            count++;
        }
        bool divider = count > 0;
        for (int i = 0; i < _processes.Count && (Expanded || count < _limit); i++)
        {
            var process = _processes[i];
            if (process.Traffic?.IsRelay != true) continue;
            yield return From(process, divider);
            divider = false;
            count++;
        }
    }

    private NetworkReading From(NetworkProcess process, bool divider = false) =>
        new(process.Name, process.Pid, process.NetworkBitsPerSec, process.Traffic, _divisor) { Divider = divider };
}
