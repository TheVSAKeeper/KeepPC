using System.Diagnostics;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks.Probes;

// A reader is measured in its own process. Closing the control pipe releases our private collector.
internal sealed class ProbeCollector : IAsyncDisposable
{
    private readonly Process _worker;

    internal static string Name(Guid id) => "KeepPC-Probe-" + id.ToString("N");

    internal ProbeCollector(Guid id)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "KeepPC.Benchmarks.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList = { "--probe-collector", id.ToString("N") }
        };
        _worker = Process.Start(start) ?? throw new InvalidOperationException("Не запущен сборщик пробы.");
    }

    internal async Task WaitForSampleAsync() =>
        ProbeRun.Require(await _worker.StandardOutput.ReadLineAsync() == "ready", "Сборщик пробы не выдал первый замер.");

    public async ValueTask DisposeAsync()
    {
        using (_worker)
        {
            _worker.StandardInput.Close();
            await _worker.WaitForExitAsync();
            ProbeRun.Require(_worker.ExitCode == 0, "Ошибка отдельного сборщика пробы.");
        }
    }

    internal static async Task<int> RunAsync(Guid id)
    {
        var session = new MonitorSession(Name(id));
        using var stop = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var collect = session.RunAsync(MonitorFixture.Period, TimeSpan.FromMinutes(15), null, stop.Token,
            _ => ready.TrySetResult());
        try
        {
            if (await Task.WhenAny(collect, ready.Task) == collect) return 1;
            Console.WriteLine("ready");
            await Task.WhenAny(collect, Task.Run(Console.ReadLine));
            return collect.IsCompleted ? 1 : 0;
        }
        finally
        {
            await stop.CancelAsync();
            await collect;
        }
    }
}
