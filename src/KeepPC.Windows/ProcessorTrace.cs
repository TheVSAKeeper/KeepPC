using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KeepPC.Windows;

public sealed record ProcessorTime(string Name, int Pid, double Milliseconds);

public sealed record ProcessorMeasurement(int Group, int Number, DateTimeOffset? StartedAtUtc,
    string? Unavailable, ProcessorTime[] Rows)
{
    public TimeSpan? Duration => StartedAtUtc == null ? null : TimeSpan.FromSeconds(1);
    public const string NeedsAdministrator = "Нужны права администратора.";
}

public static class ProcessorTrace
{
    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);

    public static Task<ProcessorMeasurement> MeasureAsync(int group, int number, CancellationToken token) =>
        MeasureAsync(group, number, token, "Core");

    internal static async Task<ProcessorMeasurement> MeasureAsync(int group, int number, CancellationToken token, string kind)
    {
        token.ThrowIfCancellationRequested();
        ProcessorMeasurement Missing(string reason) => new(group, number, null, reason, []);
        if (group != 0 || GetActiveProcessorGroupCount() != 1) return Missing("Замер по группам ЦП недоступен");
        if (number < 0 || number >= GetActiveProcessorCount(0)) return Missing("Нет такого логического процессора");
        if (!RealtimeTrace.Elevated) return Missing(ProcessorMeasurement.NeedsAdministrator);
        try
        {
            string name = RealtimeTrace.Name(kind);
            return await RunExclusiveAsync(name, number, () => TraceAsync(name, number, token)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 })
        {
            return Missing("Windows запретила трассировку");
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException or IOException)
        {
            Trace.TraceWarning("Kernel scheduling trace: {0}", ex.Message);
            return Missing("Нет данных планировщика Windows");
        }
    }

    internal static async Task<ProcessorMeasurement> RunExclusiveAsync(string name, int number, Func<Task<ProcessorMeasurement>> measure)
    {
        using var owner = new Mutex(false, name, out bool created);
        if (!created) return new(0, number, null, "Замер уже идёт в другом окне", []);
        return await measure().ConfigureAwait(false);
    }

    private static async Task<ProcessorMeasurement> TraceAsync(string name, int number, CancellationToken token)
    {
        var activity = new ProcessorIntervals(number);
        const uint Threads = 2, ContextSwitch = 0x10;
        var session = new RealtimeTrace(name, activity.Read, Threads | ContextSwitch);
        var started = DateTimeOffset.UtcNow;
        using (session)
        {
            activity.Begin();
            await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (session.Failed) return new(0, number, started, "Потеряны события планировщика Windows", []);
        var rows = activity.Milliseconds.OrderByDescending(row => row.Value).Take(3)
            .Select(row => new ProcessorTime(Name(row.Key, started), row.Key, row.Value)).ToArray();
        return new(0, number, started, rows.Length == 0 ? "Нет измеренных интервалов процессов" : null, rows);
    }

    private static string Name(int pid, DateTimeOffset started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime() <= started.UtcDateTime ? process.ProcessName : "Имя недоступно";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return "Имя недоступно"; }
    }
}

internal sealed class ProcessorIntervals(int number = 0)
{
    private static readonly Guid ThreadProvider = new("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");
    private readonly Dictionary<int, int> _threads = [];
    private long _start;
    private (double Time, int Thread, int Pid)? _last;
    internal Dictionary<int, double> Milliseconds { get; } = [];

    internal void Begin() => Volatile.Write(ref _start, Stopwatch.GetTimestamp());

    internal void Read(in RealtimeTrace.Event record, ReadOnlySpan<byte> payload)
    {
        if (record.Provider != ThreadProvider || payload.Length < 8 || record.Version < 1) return;
        int first = BitConverter.ToInt32(payload);
        int second = BitConverter.ToInt32(payload[4..]);
        switch (record.Opcode)
        {
            case 1 or 3:
                _threads[second] = first;
                break;
            case 2 or 4:
                _threads.Remove(second);
                break;
            case 36 when record.Processor == number:
                long start = Volatile.Read(ref _start);
                if (start == 0) break;
                Switch(Stopwatch.GetElapsedTime(start, record.Timestamp).TotalMilliseconds,
                    second, _threads.GetValueOrDefault(second), first, _threads.GetValueOrDefault(first));
                break;
        }
    }

    public void Switch(double time, int oldThread, int oldPid, int newThread, int newPid)
    {
        time = Math.Clamp(time, 0, 1000);
        if (_last is { } last && last.Time < time && last.Thread == oldThread && last.Pid == oldPid && oldPid > 0)
            Milliseconds[oldPid] = Milliseconds.GetValueOrDefault(oldPid) + (time - last.Time);
        _last = (time, newThread, newPid);
    }
}
