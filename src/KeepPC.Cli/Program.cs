using System.Text;
using System.Text.Json;
using KeepPC.Cli.Collectors;
using KeepPC.Cli.Formatting;
using KeepPC.Cli.Models;

namespace KeepPC.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var asJson = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase) || a.Equals("-j", StringComparison.OrdinalIgnoreCase));
        try
        {
            switch (command)
            {
                case "update":
                    return await UpdateCommand.RunAsync(args, asJson).ConfigureAwait(false);
                case "cpu":
                    return await ProcessorCommand.RunAsync(args, asJson).ConfigureAwait(false);
                case "network":
                    return NetworkCommand.Run(args, asJson);
                case "monitor":
                case "history":
                case "explain":
                    return await MonitorCommand.RunAsync(args).ConfigureAwait(false);
            }
            var options = DiagnosticOptions.Parse(command, args);
            var positional = options.Paths;
            var savePath = options.Save;
            switch (command)
            {
                case "snapshot":
                    {
                        var report = SystemCollector.CollectSnapshot(options.Seconds);
                        string? savedJson = null;
                        if (!string.IsNullOrWhiteSpace(savePath))
                        {
                            var dir = Path.GetDirectoryName(Path.GetFullPath(savePath));
                            if (!string.IsNullOrEmpty(dir))
                            {
                                Directory.CreateDirectory(dir);
                            }

                            savedJson = ConsoleFormatter.ToJson(report);
                            await File.WriteAllTextAsync(savePath, savedJson, new UTF8Encoding(false)).ConfigureAwait(false);
                        }

                        Console.WriteLine(asJson ? savedJson ?? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatSnapshot(report));
                        return 0;
                    }
                case "disk":
                    {
                        var report = SystemCollector.CollectDisk(options.Seconds);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatDisk(report));
                        return 0;
                    }
                case "procs":
                    {
                        var report = SystemCollector.CollectProcs(options.Seconds);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatProcs(report));
                        return 0;
                    }
                case "hardware":
                    {
                        var report = SystemCollector.CollectHardware();
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatHardware(report));
                        return 0;
                    }
                case "startup":
                    {
                        var report = StartupCollector.CollectStartup();
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatStartup(report));
                        return 0;
                    }
                case "eventlog":
                    {
                        var report = EventLogCollector.CollectEventLog(options.Minutes);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatEventLog(report));
                        return 0;
                    }
                case "space":
                    {
                        var rootPath = positional.Count > 0 ? positional[0] : @"C:\";
                        var report = StorageCollector.CollectSpace(rootPath, options.Top);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatSpace(report));
                        return 0;
                    }
                case "storage":
                    {
                        var report = StorageCollector.CollectStorage();
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatStorage(report));
                        return 0;
                    }
                case "errors":
                    {
                        var report = EventLogCollector.CollectErrors(options.Days, options.Top);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatErrors(report));
                        return 0;
                    }
                case "boot-check":
                    return BootCheck.Run(savePath, options.After);
                case "services":
                    {
                        var report = ServiceAudit.CollectServices();
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatServices(report));
                        return 0;
                    }
                case "diff":
                    {
                        if (positional.Count < 2)
                        {
                            await Console.Error.WriteLineAsync("Usage: keeppc diff <before.json> <after.json> [--json]").ConfigureAwait(false);
                            return 2;
                        }

                        var before = JsonSerializer.Deserialize<SnapshotReport>(await File.ReadAllTextAsync(positional[0]).ConfigureAwait(false), ReportJsonContext.Default.SnapshotReport)
                            ?? throw new InvalidOperationException($"Invalid snapshot JSON: {positional[0]}");
                        var after = JsonSerializer.Deserialize<SnapshotReport>(await File.ReadAllTextAsync(positional[1]).ConfigureAwait(false), ReportJsonContext.Default.SnapshotReport)
                            ?? throw new InvalidOperationException($"Invalid snapshot JSON: {positional[1]}");
                        var diff = SystemCollector.ComputeDiff(before, after);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(diff) : ConsoleFormatter.FormatDiff(diff));
                        return 0;
                    }
                default:
                    await Console.Error.WriteLineAsync($"Unknown command: {command}").ConfigureAwait(false);
                    PrintHelp();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            var message = command == "update" ? KeepShell.Updates.UpdateNetwork.Describe(ex) ?? ex.Message : ex.Message;
            await Console.Error.WriteLineAsync($"ERROR: {message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            keeppc – lightweight Windows PC diagnostics CLI (.NET 11)

            Diagnostic limits: snapshot/disk/procs/network 1-30 seconds, eventlog 1-1440 minutes, errors 1-90 days.
            --top accepts a positive integer.

            Commands:
              update status|check|install [--json]             Inspect, check or install KeepPC updates
              boot-check [--after <timestamp> --save <path>]    Post-logon diagnostics, JSON; saves first qualifying full boot
              monitor [--seconds 5] [--minutes 15 | --whole-session] [--samples N] [--no-archive] [--json]
                       Collect until Ctrl+C or N samples, save 30 days locally unless --no-archive
              cpu --number N [--json]                           Top processes on logical CPU N (zero-based), one second
              network [--seconds 3] [--pid N] [--json]          Network rates, applications, relays and unassigned traffic
                                                                Use --pid N --role auto|relay|app to save a rule for a program
              history [--last 5m] [--sample session/number] [--pid N] [--top 3] [--json]      Read intervals from the current session
                history --archive [--day yyyy-MM-dd | --minute session/number | --sample session/number] [--json]
                       List saved minutes or read all processes at the original resolution (30 days)
                history --usage today|yesterday|7d|30d|all [--json]    Application running, foreground and background time
                history --processes [--metric cpu] [--by-name] [--last 5m] [--pid N] [--sample session/number] [--json]
                Metrics: cpu, workingSet, private, gpu, disk, network, receive, send, read, write, threads, handles
              explain [--last 5m] [--pid N] [--top 3] [--json]      Inspect CPU, physical disk, process I/O and network peaks
              snapshot [--seconds 3] [--json] [--save <file>]   Full system snapshot + anomaly list
              disk     [--seconds 3] [--json]                   Disks, I/O, SearchIndexer, nvlog, .evtx sizes
              space    [path] [--top 12] [--json]               Parallel folder size breakdown (default C:\)
              storage  [--json]                                 Physical disks, SMART health/wear, unallocated, VSS
              procs    [--seconds 3] [--json]                   Process groups, network rates, spinners, leaks, orphans
              hardware [--json]                                 Power scheme, CPU counters, MSR drivers, GPU
              startup  [--json]                                 Run keys, Startup folders, tasks, auto drivers
              services [--json]                                 KeepGuard invariants, broken/duplicate service paths
              eventlog [--minutes 5] [--json]                   Sysmon/Security volume and top Event IDs
              errors   [--days 7] [--top 10] [--json]           System/Application Critical+Error summary
              diff     <before.json> <after.json> [--json]      Compare two saved snapshots
            """);
    }
}
