using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace KeepPC.Wpf;

internal sealed record ProcessorTime(string Name, int Pid, double Milliseconds);
internal sealed record ProcessorActivity(string Caption, params ProcessorTime[] Rows)
{
    internal static readonly ProcessorActivity NeedsAdministrator = new("Нужны права администратора.\nПерезапуск – в меню графика.");
}

internal sealed class ProcessorProbe(CancellationToken lifetime) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal Task DrainAsync() => _gate.WaitAsync();

    public void Dispose() => _gate.Dispose();

    public async Task<ProcessorActivity?> StartAsync(int group, int number, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(350), stop.Token);
            await _gate.WaitAsync(stop.Token);
            try { return await Task.Run(() => MeasureAsync(group, number, stop.Token), stop.Token); }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 } || ex.HResult == unchecked((int)0x80070005))
        {
            return AdministratorStart.IsElevated ? new("Windows запретила трассировку") : ProcessorActivity.NeedsAdministrator;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Kernel scheduling trace: {0}", ex.Message);
            return new("Нет данных планировщика Windows");
        }
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    internal static async Task<ProcessorActivity> RunExclusiveAsync(string name, Func<Task<ProcessorActivity>> measure)
    {
        using var owner = new Mutex(false, name, out bool created);
        if (!created) return new("Замер уже идёт в другом окне");
        return await measure().ConfigureAwait(false);
    }

    private static async Task<ProcessorActivity> MeasureAsync(int group, int number, CancellationToken token)
    {
        // TraceEvent exposes a flat processor number. Do not mix processor groups.
        if (group != 0 || GetActiveProcessorGroupCount() != 1) return new("Замер по группам ЦП недоступен");
        if (TraceEventSession.IsElevated() == false) return ProcessorActivity.NeedsAdministrator;
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        string name = $"KeepPC-Core-{identity.User!.Value}-{process.SessionId}";
        return await RunExclusiveAsync(name, () => TraceAsync(name, number, token)).ConfigureAwait(false);
    }

    private static async Task<ProcessorActivity> TraceAsync(string name, int number, CancellationToken token)
    {
        // TraceEvent restarts a leftover session of the same name after a crash.
        using var session = new TraceEventSession(name, TraceEventSessionOptions.Create);
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.ContextSwitch | KernelTraceEventParser.Keywords.Thread);
        var source = session.Source;
        var started = DateTime.UtcNow;
        double? offset = null;
        var activity = new ProcessorIntervals();
        source.Kernel.ThreadCSwitch += data =>
        {
            if (data.ProcessorNumber != number) return;
            offset ??= data.TimeStampRelativeMSec - (data.TimeStamp.ToUniversalTime() - started).TotalMilliseconds;
            activity.Switch(data.TimeStampRelativeMSec - offset.Value,
                data.OldThreadID, data.OldProcessID, data.NewThreadID, data.NewProcessID);
        };
        var reading = Task.Factory.StartNew(() => source.Process(), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false); }
        finally
        {
            session.Stop();
            await reading.ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        var rows = activity.Milliseconds.OrderByDescending(row => row.Value).Take(3)
            .Select(row => new ProcessorTime(Name(row.Key, started), row.Key, row.Value)).ToArray();
        return rows.Length == 0 ? new("Нет измеренных интервалов процессов") :
            new($"При наведении · {started.ToLocalTime():HH:mm:ss} · 1 с", rows);
    }

    private static string Name(int pid, DateTime started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime() <= started ? process.ProcessName : "Имя недоступно";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return "Имя недоступно"; }
    }
}

internal sealed class ProcessorIntervals
{
    private (double Time, int Thread, int Pid)? _last;
    internal Dictionary<int, double> Milliseconds { get; } = [];

    public void Switch(double time, int oldThread, int oldPid, int newThread, int newPid)
    {
        // Clip the two switches to the requested second even if stopping the session was delayed.
        time = Math.Clamp(time, 0, 1000);
        if (_last is { } last && last.Time < time && last.Thread == oldThread && last.Pid == oldPid && oldPid > 0)
            Milliseconds[oldPid] = Milliseconds.GetValueOrDefault(oldPid) + (time - last.Time);
        _last = (time, newThread, newPid);
    }
}
