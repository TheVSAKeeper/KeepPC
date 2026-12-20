using System.Diagnostics;
using System.Runtime.InteropServices;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks.Probes;

// Both the independent collector and the short-lived dotnet fixture exit on control pipe closure.
internal sealed class ProbeWorker : IAsyncDisposable
{
    private readonly Process _worker;

    internal static string Name(Guid id) => "KeepPC-Probe-" + id.ToString("N");

    internal int Pid => _worker.Id;
    internal DateTimeOffset Started => new DateTimeOffset(_worker.StartTime).ToUniversalTime();

    internal ProbeWorker(Guid? collector = null)
    {
        var dotnet = Path.GetFullPath("../../../dotnet.exe", RuntimeEnvironment.GetRuntimeDirectory());
        var start = new ProcessStartInfo(dotnet)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList = { typeof(ProbeWorker).Assembly.Location, "--probe-worker", collector?.ToString("N") ?? "fixture" }
        };
        _worker = Process.Start(start) ?? throw new InvalidOperationException("Не запущен процесс пробы.");
    }

    internal async Task WaitForReadyAsync() =>
        ProbeRun.Require(await _worker.StandardOutput.ReadLineAsync() == "ready", "Процесс пробы не готов.");

    public async ValueTask DisposeAsync()
    {
        using (_worker)
        {
            _worker.StandardInput.Close();
            await _worker.WaitForExitAsync();
            ProbeRun.Require(_worker.ExitCode == 0, "Ошибка дочернего процесса пробы.");
        }
    }

    internal static async Task<int> RunAsync(string mode)
    {
        if (mode == "fixture")
        {
            Console.WriteLine("ready");
            Console.ReadLine();
            return 0;
        }
        var id = Guid.ParseExact(mode, "N");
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
