using System.Text.Json.Serialization;
using KeepPC.Core;

namespace KeepPC.Monitor;

public enum ProcessMetric
{
    None = 0,
    Cpu = 1,
    WorkingSet = 2,
    Private = 3,
    Gpu = 4,
    Disk = 5,
    Network = 6,
    Receive = 7,
    Send = 8,
    Read = 9,
    Write = 10,
    Threads = 11,
    Handles = 12
}

public readonly record struct ProcessWindow(Guid SessionId, long First, long Last);
public readonly record struct ProcessAnchor(int Pid, long Sequence);

public readonly record struct ProcessQuery(ProcessMetric Metric, int Seconds = 0, int Pid = 0, bool ByName = false)
{
    public ProcessWindow? Window { get; init; }
    public ProcessAnchor? Series { get; init; }
    public bool Snapshot { get; init; }

    public ProcessQuery At(string key)
    {
        var sample = SampleId.Parse(key);
        return this with { Window = new(sample.Session, sample.Sequence, sample.Sequence), Snapshot = true };
    }

    internal static void Validate(ProcessQuery query)
    {
        if (query.Seconds < 0 || query.Pid < 0 || !Enum.IsDefined(query.Metric) || query.Metric == ProcessMetric.None)
            throw new ArgumentOutOfRangeException(nameof(query));
        if (query.Window is { } range && (range.SessionId == Guid.Empty || range.First <= 0 || range.Last < range.First))
            throw new ArgumentOutOfRangeException(nameof(query));
        if (query.Snapshot && (query.Window is not { } sample || sample.First != sample.Last || query.Series != null))
            throw new ArgumentOutOfRangeException(nameof(query));
        if (query.Series is { } row && (query.Window is not { } window || row.Pid < 0 || row.Sequence < window.First ||
            row.Sequence > window.Last || query.Pid != 0 && row.Pid != query.Pid))
            throw new ArgumentOutOfRangeException(nameof(query));
    }
}

public readonly record struct ProcessMoment(long Sequence, DateTimeOffset CapturedAtUtc, TimeSpan Elapsed,
    TimeSpan? SessionElapsed, bool Available, double? Value);

public sealed record ProcessStatistic(string Name, int? Pid, DateTimeOffset? StartedAtUtc, int? ParentPid,
    string? ParentName, long FirstSequence, long LastSequence, int Observed, int Measured, double? Average,
    double? Peak, long? PeakSequence, DateTimeOffset? PeakAtUtc, double? Total, ProcessAnchor Anchor)
{
    public DateTimeOffset? ParentStartedAtUtc { get; init; }
}

public sealed record ProcessReport(Guid SessionId, ProcessMetric Metric, bool ByName, double? UpperBound,
    ProcessMoment[] Samples, ProcessStatistic[] Rows)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProcessLiveEntry[]? Snapshot { get; init; }

    public string Unit => Metric switch
    {
        ProcessMetric.Cpu or ProcessMetric.Gpu => "%",
        ProcessMetric.WorkingSet or ProcessMetric.Private => "MiB",
        ProcessMetric.Disk => "B/s",
        ProcessMetric.Network or ProcessMetric.Receive or ProcessMetric.Send => "bit/s",
        ProcessMetric.Read or ProcessMetric.Write => "KiB/s",
        _ => ""
    };

    public string? TotalUnit => Metric switch
    {
        ProcessMetric.Cpu => "s",
        ProcessMetric.Disk or ProcessMetric.Network or ProcessMetric.Receive or ProcessMetric.Send or
            ProcessMetric.Read or ProcessMetric.Write => "B",
        _ => null
    };

    [JsonIgnore]
    public ProcessWindow? Window => Samples.Length > 0 ? new(SessionId, Samples[0].Sequence, Samples[^1].Sequence) : null;

    public string SampleKey(long sequence) => new SampleId(SessionId, sequence).ToString();
}
