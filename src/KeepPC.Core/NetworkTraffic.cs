using System.Text.Json.Serialization;

namespace KeepPC.Core;

public enum NetworkRole
{
    None = 0,
    AutomaticRelay = 1,
    ManualRelay = 2,
    ManualApplication = 3
}

public enum NetworkSource
{
    None = 0,
    Events = 1,
    AdministratorRequired = 2,
    TraceUnavailable = 3,
    EventsLost = 4
}

public sealed record NetworkTraffic(double? ReceiveBitsPerSec, double? SendBitsPerSec, NetworkRole Role = NetworkRole.None)
{
    public static NetworkTraffic Idle { get; } = new(0, 0);

    [JsonIgnore]
    public double? TotalBitsPerSec { get => ReceiveBitsPerSec + SendBitsPerSec ?? field; init; }

    [JsonIgnore]
    public bool IsRelay => Role is NetworkRole.AutomaticRelay or NetworkRole.ManualRelay;
}

public readonly record struct NetworkProcess(int Pid, string Name, DateTimeOffset? StartedAtUtc,
    double? NetworkBitsPerSec, NetworkTraffic? Traffic)
{
    public static NetworkProcess[] Measured(IReadOnlyList<ProcessLiveEntry> processes, int pid = 0) =>
        processes.Where(p => pid != 0 ? pid == p.Pid : p.NetworkBitsPerSec > 0 || p.Traffic?.IsRelay == true)
            .OrderByDescending(p => p.NetworkBitsPerSec)
            .ThenBy(p => p.Pid)
            .Select(p => new NetworkProcess(p.Pid, p.Name, p.StartedAtUtc, p.NetworkBitsPerSec, p.Traffic)).ToArray();
}

public sealed record NetworkAccounting(NetworkSource Source, NetworkTraffic? Unattributed)
{
    [JsonIgnore]
    public string? Limitation => Source switch
    {
        NetworkSource.Events => null,
        NetworkSource.AdministratorRequired => "Только суммарные скорости Windows. Для разделения трафика запустите сборщик от имени администратора.",
        NetworkSource.EventsLost => "Часть событий потеряна. За этот интервал показаны только суммарные скорости Windows.",
        _ => "Подробный учёт недоступен. Показаны только суммарные скорости Windows."
    };
}
