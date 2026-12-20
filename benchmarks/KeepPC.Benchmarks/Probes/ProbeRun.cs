using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KeepPC.Benchmarks.Probes;

internal sealed class ProbeRun(string directory, int seconds, bool trace)
{
    private static readonly JsonSerializerOptions ReportFormat = new() { WriteIndented = true };
    private readonly Dictionary<string, object> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unavailable = [];

    internal int Seconds { get; } = seconds;
    internal bool Trace { get; } = trace;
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
            MedianMs = (milliseconds[(count - 1) / 2] + milliseconds[count / 2]) / 2,
            P95Ms = milliseconds[(int)Math.Ceiling(count * 0.95) - 1],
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
        var cpu = process.TotalProcessorTime;
        long allocated = GC.GetTotalAllocatedBytes(precise: true);
        long start = Stopwatch.GetTimestamp();
        T value = await operation();
        double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
        long bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        process.Refresh();
        Record(name, new
        {
            ElapsedSeconds = elapsed,
            CpuMsPerSecond = (process.TotalProcessorTime - cpu).TotalMilliseconds / elapsed,
            AllocatedBytesPerSecond = bytes / elapsed,
            PrivateBytes = process.PrivateMemorySize64
        });
        return value;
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
                Runtime = RuntimeInformation.FrameworkDescription,
                Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                Seconds,
                Trace
            },
            Status = failure != null ? "failed" : _unavailable.Count == 0 ? "passed" : "partial",
            Unavailable = _unavailable,
            Error = failure?.Message,
            Results = _results
        }, ReportFormat);
    }
}
