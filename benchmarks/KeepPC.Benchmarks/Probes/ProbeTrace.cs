using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.EventPipe;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeTrace
{
    // Start synchronously. A window scenario must enter its dispatcher on the original STA thread.
    private static EventPipeSession? Begin()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_EnableDiagnostics") == "0" ||
            Environment.GetEnvironmentVariable("DOTNET_EnableDiagnostics_IPC") == "0") return null;
        try
        {
            return new DiagnosticsClient(Environment.ProcessId).StartEventPipeSession(
            [
                new("Microsoft-Windows-DotNETRuntime", EventLevel.Verbose,
                    (long)(ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Loader | ClrTraceEventParser.Keywords.Jit)),
                new(SampleProfilerTraceEventParser.ProviderName, EventLevel.Informational)
            ], requestRundown: true);
        }
        catch (Exception ex) when (ex is TimeoutException or ServerNotAvailableException)
        {
            Console.Error.WriteLine(ex);
            return null;
        }
    }

    internal static async Task RecordAsync(ProbeRun run, Func<ProbeRun, Task> check)
    {
        var scratch = Directory.CreateDirectory(run.FileName(Guid.NewGuid().ToString("N")));
        string trace = Path.Combine(scratch.FullName, "profile.nettrace");
        try
        {
            using (var stream = File.Create(trace))
            using (var session = Begin())
            {
                if (session == null)
                {
                    run.Unavailable("У процесса пробы недоступен канал диагностики .NET. Проверка выполнена без профиля.");
                    await check(run);
                    return;
                }
                var recording = session.EventStream.CopyToAsync(stream);
                try { await check(run); }
                finally
                {
                    session.Stop();
                    await recording;
                }
            }
            Summarize(run, trace);
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static void Summarize(ProbeRun run, string trace)
    {
        string index = TraceLog.CreateFromEventPipeDataFile(trace);
        using var log = new TraceLog(index);
        var managed = new Samples();
        var external = new Samples();
        var allocations = new Samples();
        var types = new Dictionary<string, int>();
        foreach (var item in log.Events)
        {
            var samples = item switch
            {
                GCAllocationTickTraceData => allocations,
                ClrThreadSampleTraceData { Type: ClrThreadSampleType.Managed } => managed,
                ClrThreadSampleTraceData { Type: ClrThreadSampleType.External } => external,
                _ => null
            };
            if (samples == null) continue;
            samples.Total++;
            samples.Threads[item.ThreadID] = samples.Threads.GetValueOrDefault(item.ThreadID) + 1;
            if (item is GCAllocationTickTraceData { TypeName: { Length: > 0 } type })
                types[type] = types.GetValueOrDefault(type) + 1;
            var stack = item.CallStack();
            if (stack != null) samples.WithStack++;
            while (stack != null)
            {
                string method = stack.CodeAddress.FullMethodName;
                if (method.StartsWith("KeepPC.", StringComparison.Ordinal) || method.StartsWith("KeepShell.", StringComparison.Ordinal))
                {
                    int parameters = method.IndexOf('(');
                    if (parameters >= 0) method = method[..parameters];
                    samples.Entries[method] = samples.Entries.GetValueOrDefault(method) + 1;
                    break;
                }
                stack = stack.Caller;
            }
        }
        run.Record("trace", new { log.EventsLost, Managed = managed, External = external, Allocations = allocations, Types = types });
        if (log.EventsLost != 0) run.Unavailable("Часть событий профиля потеряна.");
        if (managed.WithStack + external.WithStack == 0 || allocations.WithStack == 0)
            run.Unavailable("Не получены стеки для части показателей профиля.");
    }

    private sealed class Samples
    {
        public int Total { get; set; }
        public int WithStack { get; set; }
        public Dictionary<int, int> Threads { get; } = [];
        public Dictionary<string, int> Entries { get; } = [];
    }
}
