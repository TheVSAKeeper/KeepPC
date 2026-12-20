using System.ComponentModel;
using System.Diagnostics;
using KeepPC.Core;
using KeepPC.Windows;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal sealed record ProcessProfile(string? Path, string? Isolation, ProcessDetails.FileInfoEntry? File,
    IReadOnlyList<string> Parents, IReadOnlyList<string> Children, bool Live)
{
    internal static ProcessProfile Read(ProcessLiveEntry entry, ProcessFamily? family = null)
    {
        var location = ProcessDetails.Location(entry);
        var file = location.Path is { } path && !path.StartsWith(@"\\", StringComparison.Ordinal)
            ? ProcessDetails.Load(path) : null;
        if (family != null)
            return new(location.Path, location.Isolation, file, family.Parents, family.Children, ProcessDetails.Matches(entry));
        var map = Win32.GetProcessParentMap();
        if (entry.StartedAtUtc is not { } started || !ProcessDetails.Matches(entry))
            return new(location.Path, location.Isolation, file, [], [], false);

        var parents = new List<string>();
        var children = new List<string>();
        var seen = new HashSet<int> { entry.Pid };
        int pid = entry.Pid;
        var limit = started;
        while (map.TryGetValue(pid, out var link) && link.ParentPid > 0 && seen.Add(link.ParentPid))
        {
            pid = link.ParentPid;
            if (Inspect(pid) is not { } parent || parent.Started > limit) break;
            parents.Insert(0, parent.Label);
            limit = parent.Started;
        }
        foreach (var (child, link) in map)
            if (link.ParentPid == entry.Pid && child != entry.Pid && Inspect(child) is { } item && item.Started >= started)
                children.Add(item.Label);
        return new(location.Path, location.Isolation, file, parents, children, true);
    }

    private static (string Label, DateTimeOffset Started)? Inspect(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var started = new DateTimeOffset(process.StartTime);
            return ($"{process.ProcessName}  ·  PID {pid}", started);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static ResourceCard[] Statistics(ProcessLiveEntry entry, string missing) =>
    [
        new("Процессор", entry.HasCpuRate == true ? $"{entry.CpuPct:0.0} %" : missing),
        new("Рабочий набор", $"{entry.WorkingSetMb:N1} МБ"),
        new("Частная память", $"{entry.PrivateMemoryMb:N1} МБ"),
        new("Диск", entry.DiskBytesPerSec.HasValue ? ProcessRate.Bytes(entry.DiskBytesPerSec) : missing),
        new("Сеть", entry.NetworkBitsPerSec.HasValue ? Metric.Speed(entry.NetworkBitsPerSec) : missing),
        new("Приём", entry.Traffic?.ReceiveBitsPerSec is double rx ? Metric.Speed(rx) : missing),
        new("Отправка", entry.Traffic?.SendBitsPerSec is double tx ? Metric.Speed(tx) : missing),
        new("Видеокарта", entry.Gpu is { } gpu ? $"{gpu.Busy:0.0} %" : missing),
        new("Потоки", entry.Threads.ToString("N0")),
        new("Дескрипторы", entry.Handles?.ToString("N0") ?? missing),
        new("Ввод-вывод", entry.IoRate is double rate ? ProcessRate.Bytes(rate * 1024) : missing)
    ];
}
