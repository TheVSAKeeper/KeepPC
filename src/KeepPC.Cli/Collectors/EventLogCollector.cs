using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using KeepPC.Cli.Models;

namespace KeepPC.Cli.Collectors;

public static partial class EventLogCollector
{
    private const double Mb = 1024.0 * 1024.0;

    private static readonly string[] DefaultEventLogs =
    [
        "Microsoft-Windows-Sysmon/Operational",
        "Security",
        "System",
        "Application"
    ];

    public static EventLogReport CollectEventLog(int windowMinutes = 5, int maxEventsPerLog = 500)
    {
        DiagnosticOptions.Validate("--minutes", windowMinutes);
        var channels = new List<EventLogChannelDetail>();
        var targetLogs = new[] { "Microsoft-Windows-Sysmon/Operational", "Security" };

        foreach (var logName in targetLogs)
        {
            var fileSummary = CollectEventLogSummary(logName);
            var ms = (long)windowMinutes * 60_000L;
            var query = $"*[System[TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            var run = ProcessRunner.Run("wevtutil.exe", ["qe", logName, $"/q:{query}", $"/c:{maxEventsPerLog}", "/rd:true", "/f:xml"], timeoutMs: 8000);
            if (run.ExitCode != 0)
            {
                channels.Add(new EventLogChannelDetail(fileSummary, 0, windowMinutes, [], [], string.IsNullOrWhiteSpace(run.StdErr) ? $"exit {run.ExitCode}" : run.StdErr.Trim()));
                continue;
            }

            var (count, topIds, topImages) = ParseEventXmlBatch(run.StdOut);
            channels.Add(new EventLogChannelDetail(fileSummary, count, windowMinutes, topIds, topImages, null));
        }

        return new EventLogReport(DateTimeOffset.Now, channels);
    }

    public static double ParseWevtutilMaxSizeMb(string stdout)
    {
        var m = MaxSizeRegex().Match(stdout);
        if (m.Success && long.TryParse(m.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes))
        {
            return Math.Round(bytes / Mb, 1);
        }

        return 0;
    }

    public static (int Count, IReadOnlyList<CountBucket> TopEventIds, IReadOnlyList<CountBucket> TopImages) ParseEventXmlBatch(string xmlOutput)
    {
        if (string.IsNullOrWhiteSpace(xmlOutput))
        {
            return (0, [], []);
        }

        var idCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var imageCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var wrapped = $"<Events>{xmlOutput}</Events>";
        var count = 0;

        try
        {
            var doc = XDocument.Parse(wrapped);
            foreach (var ev in doc.Root?.Elements() ?? [])
            {
                count++;
                var sys = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
                var evId = sys?.Elements().FirstOrDefault(e => e.Name.LocalName == "EventID")?.Value?.Trim();
                if (!string.IsNullOrEmpty(evId))
                {
                    idCounts[evId] = idCounts.GetValueOrDefault(evId) + 1;
                }

                var data = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "EventData");
                var img = data?.Elements()
                    .FirstOrDefault(e => e.Attribute("Name")?.Value is "Image" or "NewProcessName" or "SourceImage")
                    ?.Value?.Trim();
                if (!string.IsNullOrEmpty(img))
                {
                    var leaf = Path.GetFileName(img);
                    var key = string.IsNullOrEmpty(leaf) ? img : leaf;
                    imageCounts[key] = imageCounts.GetValueOrDefault(key) + 1;
                }
            }
        }
        catch
        {
            foreach (Match m in EventIdFallbackRegex().Matches(xmlOutput))
            {
                count++;
                var id = m.Groups["value"].Value;
                idCounts[id] = idCounts.GetValueOrDefault(id) + 1;
            }
        }

        var topIds = idCounts.OrderByDescending(kv => kv.Value).Take(10).Select(kv => new CountBucket(kv.Key, kv.Value)).ToList();
        var topImgs = imageCounts.OrderByDescending(kv => kv.Value).Take(10).Select(kv => new CountBucket(kv.Key, kv.Value)).ToList();
        return (count, topIds, topImgs);
    }

    internal static List<EventLogFileSummary> CollectFileSummaries() => DefaultEventLogs.Select(CollectEventLogSummary).ToList();

    private static EventLogFileSummary CollectEventLogSummary(string logName)
    {
        var run = ProcessRunner.Run("wevtutil.exe", ["gl", logName], timeoutMs: 3000);
        var maxSizeMb = run.ExitCode == 0 ? ParseWevtutilMaxSizeMb(run.StdOut) : 0;
        var fileMatch = LogFileRegex().Match(run.StdOut);
        var rawPath = fileMatch.Success ? Environment.ExpandEnvironmentVariables(fileMatch.Groups["value"].Value.Trim()) : string.Empty;
        var metric = string.IsNullOrEmpty(rawPath) ? new FileMetric(string.Empty, false, 0, null) : FileMetric.Inspect(rawPath);
        return new EventLogFileSummary(logName, metric.Path, metric.SizeMb, maxSizeMb, metric.LastWriteLocal);
    }

    [GeneratedRegex(@"maxSize:\s*(?<value>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MaxSizeRegex();

    [GeneratedRegex(@"logFileName:\s*(?<value>.+)", RegexOptions.IgnoreCase)]
    private static partial Regex LogFileRegex();

    [GeneratedRegex(@"<EventID[^>]*>(?<value>\d+)</EventID>", RegexOptions.IgnoreCase)]
    private static partial Regex EventIdFallbackRegex();

    public static ErrorsReport CollectErrors(int days = 7, int top = 10, int maxEventsPerLog = 1000)
    {
        DiagnosticOptions.Validate("--days", days);
        DiagnosticOptions.Validate("--top", top);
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
}
