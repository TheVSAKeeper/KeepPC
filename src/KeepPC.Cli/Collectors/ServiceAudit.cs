using System.Text.RegularExpressions;
using KeepPC.Cli.Models;
using KeepPC.Windows;
using Microsoft.Win32;

namespace KeepPC.Cli.Collectors;

public static partial class ServiceAudit
{
    private static readonly HashSet<string> SharedServiceHostNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe", "cmd.exe", "dllhost.exe", "rundll32.exe", "conhost.exe",
        "services.exe", "lsass.exe", "wininit.exe", "msiexec.exe", "wudfhost.exe"
    };

    private static readonly string[] KeyServiceNames =
    [
        "Sysmon64", "SysmonDrv", "EventLog", "AorusLcdService", "amd3dvcacheSvc", "WSearch", "WinDefend"
    ];

    public static ServicesReport CollectServices()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var entries = new List<ServiceAuditEntry>();

        foreach (var isDriver in new[] { false, true })
        {
            foreach (var svc in Win32.EnumerateServices(driversOnly: isDriver))
            {
                var normalized = NormalizeServiceImagePath(svc.Path, winDir);
                var exists = !string.IsNullOrEmpty(normalized) && File.Exists(normalized);
                entries.Add(new ServiceAuditEntry(
                    svc.Name,
                    svc.DisplayName,
                    isDriver,
                    svc.State,
                    svc.StartMode,
                    svc.Path,
                    normalized,
                    exists));
            }
        }

        var auditPolicy = ReadAuditPolicyStatus();
        return AnalyzeServicesAudit(entries, auditPolicy);
    }

    public static string NormalizeServiceImagePath(string? rawPath, string? windowsDir = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var winDir = string.IsNullOrWhiteSpace(windowsDir)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : windowsDir.TrimEnd('\\');

        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
        if (expanded.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            expanded = expanded[4..];
        }

        if (expanded.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            expanded = Path.Combine(winDir, expanded[12..]);
        }

        string candidate;
        if (expanded.StartsWith('"'))
        {
            var closeIdx = expanded.IndexOf('"', 1);
            candidate = closeIdx > 1 ? expanded[1..closeIdx] : expanded.Trim('"');
        }
        else
        {
            var extMatch = ExecutablePathRegex().Match(expanded);
            if (extMatch.Success)
            {
                candidate = extMatch.Groups["path"].Value.Trim();
            }
            else
            {
                var spaceIdx = expanded.IndexOf(' ');
                candidate = spaceIdx > 0 ? expanded[..spaceIdx] : expanded;
            }
        }

        if (candidate.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith(@"syswow64\", StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.Combine(winDir, candidate);
        }

        if (Path.IsPathRooted(candidate))
        {
            try
            {
                return Path.GetFullPath(candidate);
            }
            catch
            {
                return candidate;
            }
        }

        return candidate;
    }

    public static ServicesReport AnalyzeServicesAudit(IReadOnlyList<ServiceAuditEntry> entries, AuditPolicyStatus auditPolicy)
    {
        var keySet = new HashSet<string>(KeyServiceNames, StringComparer.OrdinalIgnoreCase);
        var keyServices = entries
            .Where(e => keySet.Contains(e.Name))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var autoEntries = entries
            .Where(e => e.StartMode is "Auto" or "Boot" or "System" && !string.IsNullOrWhiteSpace(e.NormalizedPath))
            .ToList();

        var brokenAuto = autoEntries
            .Where(e => !e.PathExists && Path.IsPathRooted(e.NormalizedPath))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var duplicates = autoEntries
            .Where(e => Path.IsPathRooted(e.NormalizedPath) && !SharedServiceHostNames.Contains(Path.GetFileName(e.NormalizedPath)))
            .GroupBy(e => e.IsDriver ? $"drv|{e.NormalizedPath}" : $"svc|{e.RawPath.Trim()}", StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => new DuplicateServiceBinary(
                g.First().NormalizedPath,
                g.Select(x => x.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderBy(d => d.NormalizedPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var anomalies = new List<AnomalyItem>();
        foreach (var broken in brokenAuto)
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "ServicePath",
                $"{broken.Name} ({broken.StartMode}): файл не найден – {broken.NormalizedPath}"));
        }

        foreach (var dup in duplicates)
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "ServiceDuplicate",
                $"Дублирующие авто-службы на один файл ({string.Join(", ", dup.ServiceNames)}): {dup.NormalizedPath}"));
        }

        foreach (var req in new[] { "Sysmon64", "SysmonDrv", "EventLog" })
        {
            var match = keyServices.FirstOrDefault(s => s.Name.Equals(req, StringComparison.OrdinalIgnoreCase));
            if (match is null || !match.State.Equals("Running", StringComparison.OrdinalIgnoreCase))
            {
                anomalies.Add(new AnomalyItem(
                    AnomalySeverity.Critical,
                    "KeepGuard",
                    $"Критическая служба {req} не запущена (статус: {match?.State ?? "не найдена"})"));
            }
        }

        if (auditPolicy.ProcessCreationIncludeCmdLine != 1 || auditPolicy.SceNoApplyLegacyAuditPolicy != 1)
        {
            anomalies.Add(new AnomalyItem(
                AnomalySeverity.Warning,
                "KeepGuard",
                $"Ключи аудита 4688 отклонились: CmdLine={auditPolicy.ProcessCreationIncludeCmdLine?.ToString() ?? "-"}, SCENoApplyLegacy={auditPolicy.SceNoApplyLegacyAuditPolicy?.ToString() ?? "-"}"));
        }

        return new ServicesReport(DateTimeOffset.Now, keyServices, auditPolicy, brokenAuto, duplicates, anomalies);
    }

    private static AuditPolicyStatus ReadAuditPolicyStatus()
    {
        int? cmdLine = null;
        int? noLegacy = null;
        try
        {
            using var auditKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit");
            if (auditKey?.GetValue("ProcessCreationIncludeCmdLine_Enabled") is int c)
            {
                cmdLine = c;
            }
        }
        catch
        {
        }

        try
        {
            using var lsaKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Lsa");
            if (lsaKey?.GetValue("SCENoApplyLegacyAuditPolicy") is int l)
            {
                noLegacy = l;
            }
        }
        catch
        {
        }

        return new AuditPolicyStatus(cmdLine, noLegacy);
    }

    [GeneratedRegex(@"^(?<path>.+?\.(?:exe|sys|dll|bat|cmd))(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ExecutablePathRegex();
}
