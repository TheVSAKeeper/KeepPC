using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KeepPC.Benchmarks.Probes;

internal sealed class ProbeRun(string directory, int seconds, bool trace, bool timeline)
{
    private static readonly JsonSerializerOptions ReportFormat = new() { WriteIndented = true };
    private readonly Dictionary<string, object> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unavailable = [];

    internal int Seconds { get; } = seconds;
    internal bool Trace { get; } = trace;
    internal bool Timeline { get; } = timeline;
    internal bool RunningWindow { get; set; }
    internal int? Monitor { get; init; }
    internal bool Narrow { get; init; }
    private volatile string? _activity;
    internal string? Activity => _activity;
    internal string Folder { get; } = directory;
    internal string FileName(string name) => Path.Combine(Folder, name);
    internal void Record(string name, object value) => _results.Add(name, value);
    internal void Unavailable(string reason) => _unavailable.Add(reason);

    internal void Timings(string name, double[] milliseconds)
    {
        Array.Sort(milliseconds);
        int count = milliseconds.Length;
        Record(name, new
        {
            Count = count,
            MeanMs = milliseconds.Average(),
            MedianMs = (milliseconds[(count - 1) / 2] + milliseconds[count / 2]) / 2,
            P95Ms = milliseconds[(int)Math.Ceiling(count * 0.95) - 1],
            P99Ms = milliseconds[(int)Math.Ceiling(count * 0.99) - 1],
            MaximumMs = milliseconds[^1]
        });
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal void Measure(string name, Action operation) =>
        Measure(name, () => { operation(); return true; });

    internal readonly record struct ThreadCost(double ElapsedMs, long ThreadBytes);

    internal readonly struct ThreadTimer()
    {
        private readonly long _allocated = GC.GetAllocatedBytesForCurrentThread();
        private readonly long _start = Stopwatch.GetTimestamp();

        internal ThreadCost Read() => new(Stopwatch.GetElapsedTime(_start).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - _allocated);
    }

    internal T Measure<T>(string name, Func<T> operation)
    {
        var timer = new ThreadTimer();
        T value = operation();
        Record(name, timer.Read());
        return value;
    }

    internal Task ObserveAsync(string name, Func<Task> operation) =>
        ObserveAsync(name, async () => { await operation(); return true; });

    internal async Task<T> ObserveAsync<T>(string name, Func<Task<T>> operation)
    {
        using var process = Process.GetCurrentProcess();
        string? before = _activity;
        _activity = name;
        try
        {
            var timer = new ProcessTimer(process);
            T value = await operation();
            Record(name, timer.Read());
            return value;
        }
        finally { _activity = before; }
    }

    internal void Save(string scenario, Exception? failure)
    {
        using var output = File.Create(FileName("result.json"));
        JsonSerializer.Serialize(output, new
        {
            Scenario = scenario,
            Context = new
            {
                Build = typeof(ProbeRun).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                Modules = new
                {
                    Probe = typeof(ProbeRun).Module.ModuleVersionId,
                    Desktop = typeof(KeepPC.Wpf.MainWindow).Module.ModuleVersionId,
                    Collector = typeof(KeepPC.Monitor.MonitorSession).Module.ModuleVersionId,
                    Windows = typeof(KeepPC.Windows.WindowsSampler).Module.ModuleVersionId,
                    Core = typeof(KeepPC.Core.LiveSample).Module.ModuleVersionId
                },
                Runtime = RuntimeInformation.FrameworkDescription,
                Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                Seconds,
                Trace,
                Timeline,
                RunningWindow,
                Monitor,
                Narrow
            },
            Status = failure != null ? "failed" : _unavailable.Count == 0 ? "passed" : "partial",
            Unavailable = _unavailable,
            Error = failure?.Message,
            Results = _results
        }, ReportFormat);
    }
}
