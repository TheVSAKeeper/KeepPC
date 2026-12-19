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
            var rows = NetworkProcess.Measured(sample.Processes, pid);
            if (json)
                Console.WriteLine(ConsoleFormatter.ToJson(new NetworkReport(sample.CapturedAtUtc, sample.Elapsed,
                    devices.ExternalNetwork, devices.Network, devices.Traffic, rows)));
            else
            {
                Console.WriteLine($"{sample.CapturedAtUtc:O} · {sample.Elapsed.TotalSeconds:F2} с");
                Console.Write(NetworkFormatter.Format(rows, devices));
                if (pid != 0 && rows.Length == 0) Console.WriteLine($"Процесс с PID {pid} отсутствует в замере.");
            }
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
        finally { Console.CancelKeyPress -= Cancel; }
    }
}
