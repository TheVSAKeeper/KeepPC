using System.Diagnostics;
using KeepPC.Cli.Formatting;
using KeepPC.Windows;

namespace KeepPC.Cli;

internal sealed record NetworkReport(DateTimeOffset CapturedAtUtc, TimeSpan Elapsed,
    NetworkTotals ExternalNetwork, IReadOnlyList<NetworkActivity> Adapters, NetworkAccounting? Traffic,
    IReadOnlyList<NetworkProcess> NetworkProcesses);

internal sealed record NetworkRuleResult(int Pid, NetworkRole Role);

internal static class NetworkCommand
{
    internal static (int Seconds, int Pid, NetworkRole? Role) Parse(string[] args)
    {
        int? seconds = null, pid = null;
        NetworkRole? role = null;
        for (int i = 1; i < args.Length; i++)
        {
            string flag = args[i].ToLowerInvariant();
            if (flag is "--json" or "-j") continue;
            if (++i >= args.Length) throw new FormatException($"Укажите значение {flag}.");
            string value = args[i];
            if (flag == "--role" && !role.HasValue)
            {
                role = value switch
                {
                    "auto" => NetworkRole.None,
                    "app" => NetworkRole.ManualApplication,
                    "relay" => NetworkRole.ManualRelay,
                    _ => throw new FormatException("Укажите роль auto, app или relay.")
                };
            }
            else if (flag == "--seconds" && !seconds.HasValue && int.TryParse(value, out int duration))
            {
                DiagnosticOptions.Validate(flag, duration);
                seconds = duration;
            }
            else if (flag == "--pid" && !pid.HasValue && int.TryParse(value, out int process) && process > 0) pid = process;
            else throw new FormatException($"Проверьте параметр {flag} и его значение.");
        }
        if (role.HasValue && (pid == null || seconds != null))
            throw new FormatException("Укажите PID программы и роль, например keeppc network --pid 1234 --role relay.");
        return (seconds ?? 3, pid ?? 0, role);
    }

    internal static int Run(string[] args, bool json)
    {
        var (seconds, pid, role) = Parse(args);
        if (role.HasValue)
        {
            using var process = Process.GetProcessById(pid);
            NetworkRules.Set(pid, new DateTimeOffset(process.StartTime.ToUniversalTime()), role.Value);
            Console.WriteLine(json ? ConsoleFormatter.ToJson(new NetworkRuleResult(pid, role.Value)) :
                "Роль программы сохранена. Изменение вступит в силу со следующего замера.");
            return 0;
        }
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            stop.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try
        {
            var sample = WindowsSampler.Sample(TimeSpan.FromSeconds(seconds), stop.Token);
            var devices = sample.Devices;
            var rows = sample.Processes.Where(p => pid != 0 ? pid == p.Pid : p.NetworkBitsPerSec > 0 || p.Traffic?.IsRelay == true)
                .OrderByDescending(p => p.NetworkBitsPerSec)
                .Select(p => new NetworkProcess(p.Pid, p.Name, p.StartedAtUtc, p.NetworkBitsPerSec, p.Traffic)).ToArray();
            if (json)
                Console.WriteLine(ConsoleFormatter.ToJson(new NetworkReport(sample.CapturedAtUtc, sample.Elapsed,
                    devices.ExternalNetwork, devices.Network, devices.Traffic, rows)));
            else
            {
                Console.WriteLine($"{sample.CapturedAtUtc:O} · {sample.Elapsed.TotalSeconds:F2} с");
                Print(devices, rows);
                if (pid != 0 && rows.Length == 0) Console.WriteLine($"Процесс с PID {pid} отсутствует в замере.");
            }
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    internal static void Print(DeviceActivity devices, IReadOnlyList<NetworkProcess> rows)
    {
        static string Value(double? bps) => bps?.ToString("F0") ?? "н/д";
        static string Rates(double? rx, double? tx, double? total) =>
            $"RX={Value(rx)} TX={Value(tx)} Σ={Value(total)} bit/s";
        var external = devices.ExternalNetwork;
        if (devices.Network.Count > 0)
            Console.WriteLine($"  Внешняя сеть {Rates(external.ReceiveBps, external.SendBps, external.TotalBps)}");
        foreach (var net in devices.Network)
            Console.WriteLine($"  {net.Name} {Rates(net.ReceiveBps, net.SendBps, net.ReceiveBps + net.SendBps)}");
        if (devices.Traffic?.Limitation is { } note) Console.WriteLine($"  {note}");
        foreach (var app in rows)
        {
            string kind = app.Traffic?.IsRelay == true ? "Посредник" : "Приложение";
            Console.WriteLine($"  {kind} {app.Name} ({app.Pid}) {Rates(app.Traffic?.ReceiveBitsPerSec, app.Traffic?.SendBitsPerSec, app.NetworkBitsPerSec)}");
        }
        if (devices.Traffic?.Unattributed is { TotalBitsPerSec: > 0 } missing)
            Console.WriteLine($"  Не распределено {Rates(missing.ReceiveBitsPerSec, missing.SendBitsPerSec, missing.TotalBitsPerSec)}");
    }
}
