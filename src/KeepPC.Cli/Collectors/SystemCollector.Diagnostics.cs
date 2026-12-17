using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using KeepPC.Cli.Models;
using KeepPC.Windows;
using Microsoft.Win32;

namespace KeepPC.Cli.Collectors;

public static partial class SystemCollector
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

    public static SpaceReport CollectSpace(string rootPath = @"C:\", int topCount = 12)
    {
        topCount = Math.Clamp(topCount, 1, 50);
        var fullRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(rootPath) ? @"C:\" : rootPath);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Directory not found: {fullRoot}");
        }

        var enumOpts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var rootDir = new DirectoryInfo(fullRoot);
        var topDirs = rootDir.GetDirectories("*", enumOpts);
        var dirBytes = new long[topDirs.Length];
        var workItems = new List<(int Bucket, string DirPath)>();

        for (var i = 0; i < topDirs.Length; i++)
        {
            try
            {
                foreach (var entry in topDirs[i].EnumerateFileSystemInfos("*", enumOpts))
                {
                    if (entry.Attributes.HasFlag(FileAttributes.Directory))
                    {
                        workItems.Add((i, entry.FullName));
                    }
                    else if (entry is FileInfo f)
                    {
                        dirBytes[i] += f.Length;
                    }
                }
            }
            catch
            {
            }
        }

        Parallel.ForEach(workItems, item =>
        {
            var bytes = SumDirectoryTreeBytes(item.DirPath, enumOpts);
            if (bytes > 0)
            {
                Interlocked.Add(ref dirBytes[item.Bucket], bytes);
            }
        });

        var rankedDirs = topDirs
            .Select((d, idx) => (Dir: d, Bytes: dirBytes[idx]))
            .OrderByDescending(x => x.Bytes)
            .ThenBy(x => x.Dir.Name, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .Select(x => new DirectorySizeEntry(x.Dir.Name, x.Dir.FullName, Math.Round(x.Bytes / Gb, 2)))
            .ToList();

        var largeFiles = new List<FileMetric>();
        try
        {
            foreach (var f in rootDir.EnumerateFiles("*", enumOpts))
            {
                if (f.Length >= 100L * 1024L * 1024L)
                {
                    largeFiles.Add(new FileMetric(f.FullName, true, Math.Round(f.Length / Mb, 1), new DateTimeOffset(f.LastWriteTime)));
                }
            }
        }
        catch
        {
        }

        largeFiles = largeFiles.OrderByDescending(f => f.SizeMb).Take(10).ToList();
        return new SpaceReport(DateTimeOffset.Now, fullRoot, topCount, rankedDirs, largeFiles);
    }

    public static StorageReport CollectStorage()
    {
        var psScript = """
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $pdMap = @{}
            foreach ($pd in Get-PhysicalDisk) {
              $r = $pd | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue
              $pdMap[[string]$pd.DeviceId] = @{
                MediaType = [string]$pd.MediaType
                Health = [string]$pd.HealthStatus
                Wear = if ($null -ne $r -and $null -ne $r.Wear) { [int]$r.Wear } else { $null }
                Temp = if ($null -ne $r -and $null -ne $r.Temperature) { [int]$r.Temperature } else { $null }
                ReadErr = if ($null -ne $r -and $null -ne $r.ReadErrorsUncorrected) { [long]$r.ReadErrorsUncorrected } else { $null }
                WriteErr = if ($null -ne $r -and $null -ne $r.WriteErrorsUncorrected) { [long]$r.WriteErrorsUncorrected } else { $null }
                Hours = if ($null -ne $r -and $null -ne $r.PowerOnHours) { [int]$r.PowerOnHours } else { $null }
              }
            }
            $out = foreach ($d in Get-Disk | Sort-Object Number) {
              $unalloc = [double]$d.Size - [double]$d.AllocatedSize
              if ($unalloc -lt 0) { $unalloc = 0.0 }
              $pd = $pdMap[[string]$d.Number]
              [PSCustomObject]@{
                Number = [int]$d.Number
                FriendlyName = [string]$d.FriendlyName
                BusType = [string]$d.BusType
                MediaType = if ($pd) { $pd.MediaType } else { 'Unknown' }
                SizeGb = [math]::Round([double]$d.Size / 1GB, 1)
                UnallocatedGb = [math]::Round($unalloc / 1GB, 1)
                HealthStatus = if ($pd) { $pd.Health } else { [string]$d.HealthStatus }
                WearPct = if ($pd) { $pd.Wear } else { $null }
                TempC = if ($pd) { $pd.Temp } else { $null }
                ReadErrorsUncorrected = if ($pd) { $pd.ReadErr } else { $null }
                WriteErrorsUncorrected = if ($pd) { $pd.WriteErr } else { $null }
                PowerOnHours = if ($pd) { $pd.Hours } else { $null }
              }
            }
            ConvertTo-Json -InputObject @($out) -Compress
            """;

        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        var psRun = ProcessRunner.Run(File.Exists(psExe) ? psExe : "powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", psScript], timeoutMs: 12000);
        var disks = psRun.ExitCode == 0 ? TryParseStorageDisks(psRun.StdOut) : null;

        var vssRun = ProcessRunner.Run("vssadmin.exe", ["list", "shadowstorage"], timeoutMs: 5000);
        var vss = vssRun.ExitCode == 0 ? ParseVssShadowStorage(vssRun.StdOut) : [];

        var anomalies = EvaluateStorageAnomalies(disks ?? []);
        if (disks is null)
        {
            anomalies.Add(new(AnomalySeverity.Warning, "StorageUnavailable", "Не удалось получить сведения о физических дисках."));
        }
        if (vssRun.ExitCode != 0)
        {
            anomalies.Add(new(AnomalySeverity.Warning, "VssUnavailable", "Не удалось получить сведения о теневых копиях."));
        }
        return new StorageReport(DateTimeOffset.Now, disks ?? [], vss, anomalies);
    }

    public static ErrorsReport CollectErrors(int days = 7, int top = 10, int maxEventsPerLog = 1000)
    {
        days = Math.Clamp(days, 1, 90);
        top = Math.Clamp(top, 1, 50);
        var ms = (long)days * 86_400_000L;
        var query = $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var channels = new List<ErrorChannelSummary>();

        foreach (var logName in new[] { "System", "Application" })
        {
            var run = ProcessRunner.Run("wevtutil.exe", ["qe", logName, $"/q:{query}", $"/c:{maxEventsPerLog}", "/rd:true", "/f:xml"], timeoutMs: 10000);
            if (run.ExitCode != 0)
            {
                channels.Add(new ErrorChannelSummary(logName, days, 0, [], string.IsNullOrWhiteSpace(run.StdErr) ? $"exit {run.ExitCode}" : run.StdErr.Trim()));
                continue;
            }

            var (sampled, groups) = ParseErrorEventXmlBatch(run.StdOut, top);
            channels.Add(new ErrorChannelSummary(logName, days, sampled, groups, null));
        }

        return new ErrorsReport(DateTimeOffset.Now, days, channels);
    }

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

    public static List<DiskHealthEntry>? TryParseStorageDisks(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var trimmed = json.Trim();
        var list = new List<DiskHealthEntry>();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                for (int index = 0; index < doc.RootElement.GetArrayLength(); index++)
                {
                    list.Add(ParseDiskHealthElement(doc.RootElement[index]));
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                list.Add(ParseDiskHealthElement(doc.RootElement));
            }
            else
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        return list.OrderBy(d => d.Number).ToList();
    }

    public static List<VssShadowStorageEntry> ParseVssShadowStorage(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return [];
        }

        var result = new List<VssShadowStorageEntry>();
        string? volume = null;
        string? used = null;
        string? allocated = null;
        string? maximum = null;

        void Flush()
        {
            if (!string.IsNullOrEmpty(volume))
            {
                result.Add(new VssShadowStorageEntry(volume, used ?? "-", allocated ?? "-", maximum ?? "-"));
            }

            volume = used = allocated = maximum = null;
        }

        foreach (var raw in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("For volume:", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                var m = VolumeLetterRegex().Match(line);
                volume = m.Success ? m.Groups["volume"].Value : line["For volume:".Length..].Trim();
            }
            else if (line.StartsWith("Used Shadow Copy Storage space:", StringComparison.OrdinalIgnoreCase))
            {
                used = line["Used Shadow Copy Storage space:".Length..].Trim();
            }
            else if (line.StartsWith("Allocated Shadow Copy Storage space:", StringComparison.OrdinalIgnoreCase))
            {
                allocated = line["Allocated Shadow Copy Storage space:".Length..].Trim();
            }
            else if (line.StartsWith("Maximum Shadow Copy Storage space:", StringComparison.OrdinalIgnoreCase))
            {
                maximum = line["Maximum Shadow Copy Storage space:".Length..].Trim();
            }
        }

        Flush();
        return result;
    }

    public static List<AnomalyItem> EvaluateStorageAnomalies(IReadOnlyList<DiskHealthEntry> disks)
    {
        var items = new List<AnomalyItem>();
        foreach (var d in disks)
        {
            if (!d.HealthStatus.Equals("Healthy", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new AnomalyItem(AnomalySeverity.Critical, "StorageHealth", $"Диск {d.Number} ({d.FriendlyName}): статус {d.HealthStatus}"));
            }

            if (d.WearPct is >= 80)
            {
                items.Add(new AnomalyItem(
                    d.WearPct >= 95 ? AnomalySeverity.Critical : AnomalySeverity.Warning,
                    "StorageWear",
                    $"Диск {d.Number} ({d.FriendlyName}): износ SSD {d.WearPct}%"));
            }

            if (d.TempC is >= 60)
            {
                items.Add(new AnomalyItem(
                    d.TempC >= 70 ? AnomalySeverity.Critical : AnomalySeverity.Warning,
                    "StorageTemp",
                    $"Диск {d.Number} ({d.FriendlyName}): температура {d.TempC} C"));
            }

            if ((d.ReadErrorsUncorrected ?? 0) > 0 || (d.WriteErrorsUncorrected ?? 0) > 0)
            {
                items.Add(new AnomalyItem(
                    AnomalySeverity.Critical,
                    "StorageErrors",
                    $"Диск {d.Number} ({d.FriendlyName}): неисправленные ошибки R={d.ReadErrorsUncorrected ?? 0} W={d.WriteErrorsUncorrected ?? 0}"));
            }
        }

        return items;
    }

    public static (int Sampled, IReadOnlyList<ErrorEventGroup> TopGroups) ParseErrorEventXmlBatch(string xmlOutput, int top = 10)
    {
        if (string.IsNullOrWhiteSpace(xmlOutput))
        {
            return (0, []);
        }

        var buckets = new Dictionary<(string Provider, string EventId), ErrorAccumulator>();
        var sampled = 0;

        try
        {
            var doc = XDocument.Parse($"<Events>{xmlOutput}</Events>");
            foreach (var ev in doc.Root?.Elements() ?? [])
            {
                sampled++;
                var sys = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
                var provider = sys?.Elements().FirstOrDefault(e => e.Name.LocalName == "Provider")?.Attribute("Name")?.Value?.Trim() ?? "Unknown";
                var evId = sys?.Elements().FirstOrDefault(e => e.Name.LocalName == "EventID")?.Value?.Trim() ?? "0";
                var levelStr = sys?.Elements().FirstOrDefault(e => e.Name.LocalName == "Level")?.Value?.Trim();
                var isCritical = levelStr == "1";

                DateTimeOffset? ts = null;
                var sysTime = sys?.Elements().FirstOrDefault(e => e.Name.LocalName == "TimeCreated")?.Attribute("SystemTime")?.Value;
                if (!string.IsNullOrEmpty(sysTime) && DateTimeOffset.TryParse(sysTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTs))
                {
                    ts = parsedTs;
                }

                var data = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "EventData");
                var sampleDetail = data?.Elements()
                    .Select(e => e.Value?.Trim())
                    .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && v.Length <= 120);

                var key = (provider, evId);
                if (!buckets.TryGetValue(key, out var acc))
                {
                    acc = new ErrorAccumulator();
                    buckets[key] = acc;
                }

                acc.Count++;
                if (isCritical)
                {
                    acc.CriticalCount++;
                }

                if (acc.SampleDetail is null && !string.IsNullOrWhiteSpace(sampleDetail))
                {
                    acc.SampleDetail = sampleDetail;
                }

                if (ts is not null && (acc.LatestUtc is null || ts > acc.LatestUtc))
                {
                    acc.LatestUtc = ts;
                }
            }
        }
        catch
        {
            return (sampled, []);
        }

        var groups = buckets
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key.Provider, StringComparer.OrdinalIgnoreCase)
            .Take(top)
            .Select(kv => new ErrorEventGroup(kv.Key.Provider, kv.Key.EventId, kv.Value.Count, kv.Value.CriticalCount, kv.Value.SampleDetail, kv.Value.LatestUtc))
            .ToList();

        return (sampled, groups);
    }

    private sealed class ErrorAccumulator
    {
        public int Count;
        public int CriticalCount;
        public string? SampleDetail;
        public DateTimeOffset? LatestUtc;
    }

    private static long SumDirectoryTreeBytes(string rootDir, EnumerationOptions enumOpts)
    {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(cur).EnumerateFileSystemInfos("*", enumOpts))
                {
                    if (entry.Attributes.HasFlag(FileAttributes.Directory))
                    {
                        stack.Push(entry.FullName);
                    }
                    else if (entry is FileInfo f)
                    {
                        total += f.Length;
                    }
                }
            }
            catch
            {
            }
        }

        return total;
    }

    private static DiskHealthEntry ParseDiskHealthElement(JsonElement el)
    {
        return new DiskHealthEntry(
            GetInt(el, "Number") ?? 0,
            GetString(el, "FriendlyName"),
            GetString(el, "BusType"),
            GetString(el, "MediaType"),
            GetDouble(el, "SizeGb"),
            GetDouble(el, "UnallocatedGb"),
            GetString(el, "HealthStatus"),
            GetInt(el, "WearPct"),
            GetInt(el, "TempC"),
            GetLong(el, "ReadErrorsUncorrected"),
            GetLong(el, "WriteErrorsUncorrected"),
            GetInt(el, "PowerOnHours"));
    }

    private static string GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static double GetDouble(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static int? GetInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static long? GetLong(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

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

    [GeneratedRegex(@"\((?<volume>[A-Za-z]:)\)")]
    private static partial Regex VolumeLetterRegex();
}
