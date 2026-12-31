using KeepPC.Core;
using KeepPC.Windows;

namespace KeepPC.Monitor;

internal sealed class UsageCollector : IAsyncDisposable
{
    private readonly ForegroundMonitor _focus = new();
    private readonly UsageHistory _history;
    private readonly Lock _gate = new();

    internal UsageCollector(Guid session, TimeSpan period, TimeSpan? retention)
    {
        _history = new(session, _focus.SessionId, period, retention, ForegroundMonitor.ApplicationKey);
    }

    internal void Append(LiveSample sample, long sequence)
    {
        var focus = _focus.Read();
        lock (_gate) _history.Append(sample.Processes, DateTimeOffset.UtcNow, sequence, focus);
    }

    internal UsageReport Read(UsagePeriod period)
    {
        lock (_gate) return _history.Read(period, DateOnly.FromDateTime(DateTime.Now));
    }

    public ValueTask DisposeAsync()
    {
        _focus.Dispose();
        return ValueTask.CompletedTask;
    }
}
