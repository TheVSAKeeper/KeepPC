using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using KeepPC.Cli.Models;

namespace KeepPC.Cli.Collectors;

public static partial class StorageCollector
{
    private const double Mb = 1024.0 * 1024.0;
    private const double Gb = 1024.0 * 1024.0 * 1024.0;

    public static SpaceReport CollectSpace(string rootPath = @"C:\", int topCount = 12)
    {
        DiagnosticOptions.Validate("--top", topCount);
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

    [GeneratedRegex(@"\((?<volume>[A-Za-z]:)\)")]
    private static partial Regex VolumeLetterRegex();
}
