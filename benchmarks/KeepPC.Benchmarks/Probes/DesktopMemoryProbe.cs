using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using KeepPC.Monitor;
using Microsoft.Diagnostics.Tracing;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class DesktopMemoryProbe
{
    private readonly record struct Reading(DateTime At, double Seconds, double CpuMs, long PrivateBytes, long WorkingSetBytes,
        int Handles, uint? GdiObjects, uint? UserObjects, string State);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetForegroundWindow();

    internal static async Task RunAsync(ProbeRun run, int processId)
    {
        using var target = Process.GetProcessById(processId);
        using var self = Process.GetCurrentProcess();
        Require(target.SessionId == self.SessionId && target.ProcessName == "KeepPC.Desktop" &&
            target.MainModule?.FileVersionInfo.ProductName == "KeepPC.Desktop" && target.MainWindowHandle != 0,
            "Выберите работающее окно KeepPC в текущем сеансе Windows.");
        var start = target.StartTime;
        var version = target.MainModule!.FileVersionInfo.ProductVersion;
        var monitor = new MonitorSession();
        var before = await monitor.ReadAsync(new HistoryQuery(3, 1, 0), CancellationToken.None);
        var readings = new List<Reading>();
        var memory = new RuntimeMemory();
        using var session = await RuntimeMemory.StartAsync(processId);
        using var events = new EventPipeEventSource(session.EventStream);
        memory.Subscribe(events);
        var reader = Task.Run(() => events.Process());
        using var timer = new PeriodicTimer(MonitorFixture.Period);
        var clock = Stopwatch.StartNew();
        try
        {
            // The first counter group covers the first second. Include it before timing the requested span.
            do
            {
                await Task.WhenAny(reader, timer.WaitForNextTickAsync().AsTask());
                if (reader.IsCompleted)
                {
                    await reader;
                    throw new InvalidOperationException("Сеанс измерений .NET завершился раньше времени.");
                }
                target.Refresh();
                Require(!target.HasExited && target.StartTime == start && target.MainWindowHandle != 0,
                    "Исходное окно KeepPC закрылось.");
                nint window = target.MainWindowHandle;
                string state = IsIconic(window) ? "minimized" : GetForegroundWindow() == window ? "foreground" : "background";
                readings.Add(new(DateTime.UtcNow, clock.Elapsed.TotalSeconds, target.TotalProcessorTime.TotalMilliseconds,
                    target.PrivateMemorySize64, target.WorkingSet64, target.HandleCount, ProbeTimeline.Resources(target, 0),
                    ProbeTimeline.Resources(target, 1), state));
            } while (clock.Elapsed < TimeSpan.FromSeconds(run.Seconds) + MonitorFixture.Period / 2);

            // Let the last group close inside its matching interval, even when the OS timer runs first.
            await Task.WhenAny(reader, Task.Delay(MonitorFixture.Period / 2));
            if (reader.IsCompleted) await reader;
        }
        finally
        {
            if (!reader.IsCompleted) await Task.Run(session.Stop);
            await reader;
        }
        var after = await monitor.ReadAsync(new HistoryQuery(3, 1, 0), CancellationToken.None);
        Require(before.SessionId == after.SessionId && before.LastSequence < after.LastSequence &&
            before.Period == after.Period && before.Retention == after.Retention,
            "Сменился сборщик, его настройки или не появились новые замеры.");
        run.Record("collector", new
        {
            From = before.LastSequence,
            To = after.LastSequence,
            PeriodSeconds = before.Period.TotalSeconds,
            RetentionSeconds = before.Retention.TotalSeconds
        });
        run.Record("target", new
        {
            Build = version,
            AgeSeconds = (readings[0].At - start.ToUniversalTime()).TotalSeconds,
            States = readings.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count()),
            events.EventsLost,
            FullCollections = memory.Collections.Count,
            Cores = Environment.ProcessorCount
        });
        Require(events.EventsLost == 0, "Потеряны события измерения кучи .NET.");
        File.WriteAllLines(run.FileName("collections.jsonl"), memory.Collections.Select(c => JsonSerializer.Serialize(c)));
        WriteTimeline(run, readings, memory.Samples);
    }

    private static void WriteTimeline(ProbeRun run, List<Reading> readings, List<RuntimeMemory.Sample> counters)
    {
        // OS counters are taken on schedule, independently of EventPipe buffering.
        using var output = new ProbeTimeline(run);
        int next = 0, matched = 0;
        double maxSkew = 0;
        Reading? first = null;
        long startAllocated = 0;
        foreach (var sample in counters)
        {
            while (next + 1 < readings.Count &&
                (readings[next + 1].At - sample.At).Duration() < (readings[next].At - sample.At).Duration()) next++;
            if (next == readings.Count) break;
            var os = readings[next];
            var skew = os.At - sample.At;
            if (skew.Duration() > MonitorFixture.Period / 2) continue;
            maxSkew = Math.Max(maxSkew, skew.Duration().TotalMilliseconds);
            if (first == null) startAllocated = sample.AllocatedBytes;
            first ??= os;
            output.Write(new(os.Seconds - first.Value.Seconds, os.CpuMs - first.Value.CpuMs, sample.AllocatedBytes - startAllocated, os.PrivateBytes,
                os.WorkingSetBytes, os.Handles, os.GdiObjects, os.UserObjects, sample.ManagedBytes,
                sample.CommittedBytes, sample.FullCollection, os.State, AtUtc: os.At, SkewMs: skew.TotalMilliseconds));
            next++;
            matched++;
        }
        run.Record("alignment", new { Matched = matched, Windows = readings.Count, Runtime = counters.Count, MaxSkewMs = maxSkew });
        Require(matched >= 2, "Получено меньше двух пар показаний Windows и .NET.");
        if (matched < run.Seconds + 1L || matched != counters.Count || matched != readings.Count)
            run.Unavailable("Часть показаний Windows и .NET не удалось сопоставить. Проверьте длительность записи.");
    }
}
