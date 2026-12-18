using KeepPC.Cli.Models;
using KeepPC.Windows;
using Microsoft.Win32;

namespace KeepPC.Cli.Collectors;

public static class StartupCollector
{
    public static StartupReport CollectStartup()
    {
        var registry = new List<StartupEntry>();
        var folders = new List<StartupEntry>();
        var tasks = new List<StartupEntry>();
        var drivers = new List<DriverStatus>();
        var sources = new List<StartupSource>();

        void RegistrySource(RegistryKey root, string path, string name) =>
            sources.Add(ReadSource(nameof(StartupReport.RegistryRun), name, () =>
            {
                using var key = root.OpenSubKey(path);
                if (key == null) return;
                foreach (var value in key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase))
                {
                    var command = key.GetValue(value)?.ToString() ?? throw new IOException();
                    registry.Add(new(name, value, command, "Enabled"));
                }
            }));

        void FolderSource(Environment.SpecialFolder folder, string name) =>
            sources.Add(ReadSource(nameof(StartupReport.StartupFolders), name, () =>
                ReadStartupFolder(Environment.GetFolderPath(folder), name, folders)));

        RegistrySource(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", @"HKCU\Run");
        RegistrySource(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\Run");
        RegistrySource(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", @"HKLM\WOW6432\Run");
        FolderSource(Environment.SpecialFolder.Startup, "UserStartup");
        FolderSource(Environment.SpecialFolder.CommonStartup, "CommonStartup");
        sources.Add(ReadTasks(ProcessRunner.Run("schtasks.exe", ["/Query", "/FO", "CSV", "/V"], timeoutMs: 6000), tasks));
        sources.Add(ReadSource(nameof(StartupReport.AutoMonitoringDrivers), "Drivers", () =>
        {
            var monitored = Win32.EnumerateServices(driversOnly: true, out bool complete)
                .Where(d => SystemCollector.IsMonitoredDriver(d.Name)).ToList();
            drivers.AddRange(monitored.Where(d => d.StartMode is "Auto" or "System" or "Boot")
                .Select(d => new DriverStatus(d.Name, d.DisplayName, d.State, d.StartMode, d.Path))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase));
            if (!complete || monitored.Any(d => d.StartMode == "Unknown")) throw new IOException();
        }));
        return new StartupReport(DateTimeOffset.Now, registry, folders, tasks, drivers) { Sources = sources };
    }

    internal static StartupSource ReadSource(string section, string name, Action read)
    {
        try
        {
            read();
            return new(section, name, null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(section, name, "Нет доступа к источнику.");
        }
        catch (IOException)
        {
            return new(section, name, "Не удалось прочитать все записи.");
        }
    }

    private static void ReadStartupFolder(string folder, string label, List<StartupEntry> target)
    {
        if (string.IsNullOrEmpty(folder)) throw new DirectoryNotFoundException();

        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            target.Add(new StartupEntry(label, name, file, "Enabled"));
        }
    }

    internal static StartupSource ReadTasks(ProcessRunner.RunResult run, List<StartupEntry> list)
    {
        var lines = run.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        // schtasks quotes every field, but also emits raw quotes in commands and line breaks in descriptions.
        const string separator = "\",\"";
        var header = lines.FirstOrDefault();
        int width = header?.Split(separator).Length ?? 0;
        bool incomplete = header != null && width < 9;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var row = lines[i];
            if (row == header) continue;
            if (!row.EndsWith('"'))
            {
                int first = i;
                while (i + 1 < lines.Length && !lines[i].EndsWith('"') && !lines[i + 1].StartsWith('"')) i++;
                row = string.Join("\n", lines, first, i - first + 1);
            }
            if (row.Length < 2 || !row.StartsWith('"') || !row.EndsWith('"'))
            {
                incomplete = true;
                continue;
            }
            string[] cols = row[1..^1].Split(separator);
            if (cols.Length < 9 || cols.Length != width)
            {
                incomplete = true;
                continue;
            }

            var taskName = cols[1];
            if (taskName.Equals("TaskName", StringComparison.OrdinalIgnoreCase) ||
                taskName.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                !seen.Add(taskName))
            {
                continue;
            }

            var status = cols[3];
            var action = cols[8];
            list.Add(new StartupEntry("TaskScheduler", taskName, action, status));
        }

        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        string? error = run.TimedOut ? "Истекло время ожидания планировщика." :
            run.ExitCode != 0 ? "Не удалось запросить список задач." :
            incomplete ? "Часть записей планировщика не распознана." : null;
        return new(nameof(StartupReport.ScheduledTasks), "TaskScheduler", error);
    }
}
