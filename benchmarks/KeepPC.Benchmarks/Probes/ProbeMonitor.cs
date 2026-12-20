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
        Action<SamplerStage>? begin = null)
    {
        string kind = "Probe-" + Guid.NewGuid().ToString("N");
        try
        {
            foreach (var sample in WindowsSampler.Observe(period, token, kind, begin)) yield return sample;
        }
        finally
        {
            if (Mutex.TryOpenExisting(RealtimeTrace.Name(kind), out var owner))
            {
                owner.Dispose();
                throw new InvalidOperationException("Сборщик не освободил имя трассировки пробы.");
            }
        }
    }
}
