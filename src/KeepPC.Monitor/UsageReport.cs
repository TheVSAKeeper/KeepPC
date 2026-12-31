namespace KeepPC.Monitor;

public enum UsagePeriod
{
    None = 0,
    Today = 1,
    Yesterday = 2,
    Week = 3,
    Month = 4,
    All = 5
}

public enum UsageState
{
    Unknown = 0,
    Foreground = 1,
    Background = 2,
    Closed = 3,
    Gap = 4
}

public readonly record struct UsageInterval(DateTimeOffset From, DateTimeOffset Until, UsageState State,
    int Pid, DateTimeOffset Started, long Sequence);

public sealed record UsageRow(string Name, string Identity, TimeSpan Total, TimeSpan Foreground, TimeSpan Background,
    int Launches, UsageInterval[] Intervals)
{
    public TimeSpan Unknown => Total - Foreground - Background;
}

public sealed record UsageReport(UsagePeriod Period, Guid SessionId, DateTimeOffset? From, DateTimeOffset? Until,
    TimeSpan Observed, TimeSpan KnownFocus, UsageRow[] Rows, string? Warning = null, bool HasGaps = false);

internal readonly record struct DailyUsage(string Name, long Total, long Foreground, long Background, int Launches);

internal sealed class UsageDay
{
    public DateTimeOffset From { get; set; }
    public DateTimeOffset Until { get; set; }
    public bool HasGaps { get; set; }
    public long Observed { get; set; }
    public long KnownFocus { get; set; }
    public Dictionary<string, DailyUsage> Apps { get; init; } = [];

    internal void Add(string key, string name, long duration, UsageState state, int launches)
    {
        var item = Apps.GetValueOrDefault(key);
        Apps[key] = new(name, item.Total + duration,
            item.Foreground + (state == UsageState.Foreground ? duration : 0),
            item.Background + (state == UsageState.Background ? duration : 0), item.Launches + launches);
    }
}
