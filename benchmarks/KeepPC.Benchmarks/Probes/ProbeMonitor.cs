using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Windows;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeMonitor
{
    internal static string Channel(Guid id) => "KeepPC-Probe-" + id.ToString("N");

    internal static MonitorSession Session(Guid id, Action? started = null) =>
        new(Channel(id), (period, token) =>
        {
            started?.Invoke();
            return Observe(period, token);
        });

    internal static IEnumerable<LiveSample> Observe(TimeSpan period, CancellationToken token,
        ISamplerObserver? observer = null)
    {
        string kind = NewTraceKind();
        try
        {
            foreach (var sample in WindowsSampler.Observe(period, token, kind, observer)) yield return sample;
        }
        finally { CheckReleased(kind); }
    }

    internal static string NewTraceKind() => "Probe-" + Guid.NewGuid().ToString("N");

    internal static void CheckReleased(string kind)
    {
        if (Mutex.TryOpenExisting(RealtimeTrace.Name(kind), out var owner))
        {
            owner.Dispose();
            throw new InvalidOperationException("Сборщик не освободил имя трассировки пробы.");
        }
    }
}
