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
        var asJson = args.Any(a => a is "--json" or "-j");
        var seconds = ParseIntOption(args, "--seconds", 3);
        var minutes = ParseIntOption(args, "--minutes", 5);
        var days = ParseIntOption(args, "--days", 7);
        var top = ParseIntOption(args, "--top", command == "errors" ? 10 : 12);
        var savePath = ParseStringOption(args, "--save");
        var positional = GetPositionalArgs(args);

        try
        {
            switch (command)
            {
                case "update":
                    return await UpdateCommand.RunAsync(args, asJson).ConfigureAwait(false);
                case "monitor":
                case "history":
                case "explain":
                    return await MonitorCommand.RunAsync(args).ConfigureAwait(false);
                case "snapshot":
                    {
                        var report = SystemCollector.CollectSnapshot(seconds);
                        if (!string.IsNullOrWhiteSpace(savePath))
                        {
                            var dir = Path.GetDirectoryName(Path.GetFullPath(savePath));
                            if (!string.IsNullOrEmpty(dir))
                            {
                                Directory.CreateDirectory(dir);
                            }

                            await File.WriteAllTextAsync(savePath, ConsoleFormatter.ToJson(report), new UTF8Encoding(false)).ConfigureAwait(false);
                        }

                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatSnapshot(report));
                        return 0;
                    }
                case "disk":
                    {
                        var report = SystemCollector.CollectDisk(seconds);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatDisk(report));
                        return 0;
                    }
                case "procs":
                    {
                        var report = SystemCollector.CollectProcs(seconds);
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
                        var report = EventLogCollector.CollectEventLog(minutes);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatEventLog(report));
                        return 0;
                    }
                case "space":
                    {
                        var rootPath = positional.Count > 0 ? positional[0] : @"C:\";
                        var report = StorageCollector.CollectSpace(rootPath, top);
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
                        var report = EventLogCollector.CollectErrors(days, top);
                        Console.WriteLine(asJson ? ConsoleFormatter.ToJson(report) : ConsoleFormatter.FormatErrors(report));
                        return 0;
                    }
                case "boot-check":
                    return BootCheck.Run(savePath, ParseStringOption(args, "--after"));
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
            await Console.Error.WriteLineAsync($"ERROR: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static List<string> GetPositionalArgs(string[] args)
    {
        var valueFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--seconds", "--minutes", "--days", "--top", "--save"
        };
        var result = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (valueFlags.Contains(args[i]))
            {
                i++;
                continue;
            }

            if (args[i].StartsWith('-'))
            {
                continue;
            }

            result.Add(args[i]);
        }

        return result;
    }

    private static int ParseIntOption(string[] args, string flag, int fallback)
    {
        var idx = Array.IndexOf(args, flag);
        return idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out var val) ? val : fallback;
    }

    private static string? ParseStringOption(string[] args, string flag)
    {
        var idx = Array.IndexOf(args, flag);
        return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : null;
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            keeppc – lightweight Windows PC diagnostics CLI (.NET 11)

            Commands:
              update status|check|install [--json]             Inspect, check or install KeepPC updates
              boot-check [--after <timestamp> --save <path>]    Post-logon diagnostics, JSON; saves first qualifying full boot
              monitor [--seconds 5] [--minutes 15] [--samples N] [--json]    Collect in memory until Ctrl+C or N samples
              history [--last 5m] [--sample session/number] [--pid N] [--top 3] [--json]      Read intervals from the current session
              explain [--last 5m] [--pid N] [--top 3] [--json]      Inspect CPU, physical disk and process I/O peaks
              snapshot [--seconds 3] [--json] [--save <file>]   Full system snapshot + anomaly list
              disk     [--seconds 3] [--json]                   Disks, I/O, SearchIndexer, nvlog, .evtx sizes
              space    [path] [--top 12] [--json]               Parallel folder size breakdown (default C:\)
              storage  [--json]                                 Physical disks, SMART health/wear, unallocated, VSS
              procs    [--seconds 3] [--json]                   Process groups, spinners, leaks, orphans
              hardware [--json]                                 Power scheme, CPU counters, MSR drivers, GPU
              startup  [--json]                                 Run keys, Startup folders, tasks, auto drivers
              services [--json]                                 KeepGuard invariants, broken/duplicate service paths
              eventlog [--minutes 5] [--json]                   Sysmon/Security volume and top Event IDs
              errors   [--days 7] [--top 10] [--json]           System/Application Critical+Error summary
              diff     <before.json> <after.json> [--json]      Compare two saved snapshots
            """);
    }
}
