using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

internal sealed class HistoryClock : TimeProvider
{
    public int Seconds { get; set; }
    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => Seconds;

    internal void Advance(SampleHistory history, int seconds, Func<int, LiveSample> frame)
    {
        for (int i = 0; i < seconds; i++) history.Append(frame(++Seconds));
    }
}

internal static class MonitorFixture
{
    internal static readonly TimeSpan Period = TimeSpan.FromSeconds(1);
    internal static readonly CpuSummary Cpu = new(20, 25, 4900, 32);

    internal static ProcessLiveEntry Process(int pid, string name, double cpu) =>
        new(pid, 0, name, "", true, cpu, pid, pid, 100, 4, pid, pid, 0, 0)
        {
            StartedAtUtc = DateTimeOffset.UnixEpoch,
            HasCpuRate = true,
            HasReadRate = true,
            HasWriteRate = true
        };

    internal static ProcessLiveEntry[] Processes(int count = 330) =>
        Enumerable.Range(1, count).Select(i => Process(i, $"app-{i}", i / 1000d)).ToArray();

    internal static (ProcessLiveEntry[] First, ProcessLiveEntry[] Second) PackingRows(int count, int changed, int reading = 0)
    {
        var first = Processes(count);
        var second = first.Select((p, index) => p with
        {
            WorkingSetMb = p.WorkingSetMb + 1,
            CpuPct = index < changed ? p.CpuPct + 0.1 : p.CpuPct,
            ReadKbPerSec = index < reading ? p.ReadKbPerSec + 1 : p.ReadKbPerSec
        }).ToArray();
        return (first, second);
    }

    private static readonly DeviceActivity NoDevices = new([], []);

    internal static SampleHistory Capture(int seconds, TimeSpan? retention, Func<int, LiveSample> frame)
    {
        var clock = new HistoryClock();
        var history = new SampleHistory(Period, retention, clock);
        clock.Advance(history, seconds, frame);
        return history;
    }

    internal static LiveSample Sample(int seconds, IReadOnlyList<ProcessLiveEntry> rows,
        CpuSummary? cpu = null, DeviceActivity? devices = null) =>
        new(DateTimeOffset.UnixEpoch.AddSeconds(seconds), Period, cpu ?? Cpu,
            new(64, 32, 32, 80, 35, null, null), [], rows, null, null)
        { Devices = devices ?? NoDevices };
}
