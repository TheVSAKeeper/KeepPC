using KeepPC.Cli.Models;
using KeepPC.Windows;
using Microsoft.Win32;

namespace KeepPC.Cli.Collectors;

public static class StartupCollector
{
    public static StartupReport CollectStartup()
    {
        var regEntries = new List<StartupEntry>();
        ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU\\Run", regEntries);
        ReadRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKLM\\Run", regEntries);
        ReadRunKey(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM\\WOW6432\\Run", regEntries);

        var startupFolders = new List<StartupEntry>();
        var userStartup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        var commonStartup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        ReadStartupFolder(userStartup, "UserStartup", startupFolders);
        ReadStartupFolder(commonStartup, "CommonStartup", startupFolders);

        var tasks = CollectNonMicrosoftScheduledTasks();
        var autoDrivers = Win32.EnumerateServices(driversOnly: true)
            .Where(d => d.StartMode is "Auto" or "System" or "Boot" &&
                        SystemCollector.IsMonitoredDriver(d.Name))
            .Select(d => new DriverStatus(d.Name, d.DisplayName, d.State, d.StartMode, d.Path))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new StartupReport(DateTimeOffset.Now, regEntries, startupFolders, tasks, autoDrivers);
    }

    private static void ReadRunKey(RegistryKey root, string subKey, string label, List<StartupEntry> target)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            if (key is null)
            {
                return;
            }

            foreach (var name in key.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                var val = key.GetValue(name)?.ToString() ?? string.Empty;
                target.Add(new StartupEntry(label, name, val, "Enabled"));
            }
        }
        catch
        {
        }
    }

    private static void ReadStartupFolder(string folder, string label, List<StartupEntry> target)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;
        }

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

    private static List<StartupEntry> CollectNonMicrosoftScheduledTasks()
    {
        var list = new List<StartupEntry>();
        var run = ProcessRunner.Run("schtasks.exe", ["/Query", "/FO", "CSV", "/V"], timeoutMs: 6000);
        if (run.ExitCode != 0)
        {
            return list;
        }

        var lines = run.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var cols = SplitCsvLine(lines[i]);
            if (cols.Count < 9)
            {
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

        return list.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> SplitCsvLine(string line)
    {
        var cols = new List<string>();
        var inQuotes = false;
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (line[i] == ',' && !inQuotes)
            {
                cols.Add(line[start..i].Trim().Trim('"'));
                start = i + 1;
            }
        }

        cols.Add(line[start..].Trim().Trim('"'));
        return cols;
    }
}
