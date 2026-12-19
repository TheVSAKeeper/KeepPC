namespace KeepPC.Monitor;

internal readonly record struct SampleId(Guid Session, long Sequence)
{
    public override string ToString() => $"{Session:N}/{Sequence}";

    internal bool Matches(HistoryPoint point, Guid session) =>
        point.Sequence == Sequence && (point.SourceSessionId ?? session) == Session;

    internal static SampleId Parse(string key)
    {
        if (key.Length > 33 && key[32] == '/' && Guid.TryParseExact(key.AsSpan(0, 32), "N", out var session) &&
            long.TryParse(key.AsSpan(33), out long sequence))
        {
            var id = new SampleId(session, sequence);
            if (id.ToString() == key) return id;
        }
        throw Unavailable();
    }

    internal static InvalidOperationException Unavailable() =>
        new("Замер недоступен. Проверьте сеанс и срок хранения истории.");
}

public static class HistoryAnalysis
{
    public static string SampleKey(this HistoryReport report, long sequence) =>
        new SampleId(report.Samples.FirstOrDefault(point => point.Sequence == sequence)?.SourceSessionId ?? report.SessionId, sequence).ToString();

    public static string SampleKey(this HistoryReport report, HistoryPoint point) =>
        new SampleId(point.SourceSessionId ?? report.SessionId, point.Sequence).ToString();

    public static HistoryReport SelectSample(this HistoryReport report, string key) =>
        report.SelectSample(SampleId.Parse(key));

    internal static HistoryReport SelectSample(this HistoryReport report, SampleId id)
    {
        var point = report.Samples.FirstOrDefault(p => id.Matches(p, report.SessionId)) ?? throw SampleId.Unavailable();
        return report with { Samples = [point] };
    }

    public static HistoryReport Peaks(this HistoryReport report)
    {
        var peaks = new HistoryPeaks();
        for (int i = 0; i < report.Samples.Count; i++)
            peaks.Add(i, report.Samples[i]);
        return report with { Samples = peaks.Select(i => report.Samples[i]) };
    }
}
