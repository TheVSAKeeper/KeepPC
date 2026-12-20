using System.Diagnostics;
using static KeepPC.Benchmarks.Probes.ProbeProcess;

namespace KeepPC.Benchmarks.Probes;

// All workers exit on control pipe closure, including a parent process failure.
internal sealed class ProbeWorker : IAsyncDisposable
{
    private readonly Process _worker;

    internal int Pid => _worker.Id;
    internal DateTimeOffset Started => new DateTimeOffset(_worker.StartTime).ToUniversalTime();

    internal ProbeWorker(Guid? collector = null) : this(collector?.ToString("N") ?? "fixture") { }

    internal ProbeWorker(string mode)
    {
        var start = Command(Dotnet, typeof(ProbeWorker).Assembly.Location, "--probe-worker", mode);
        start.RedirectStandardInput = true;
        _worker = Process.Start(start) ?? throw new InvalidOperationException("Не запущен процесс пробы.");
    }

    internal async Task<string> ReadAsync() => await _worker.StandardOutput.ReadLineAsync()
        ?? throw new InvalidOperationException("Процесс пробы не прислал ответ.");

    internal async Task WaitForReadyAsync() =>
        ProbeRun.Require(await ReadAsync() == "ready", "Процесс пробы не готов.");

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
        if (mode == "path") return LaunchProbe.CheckOwnPath() ? 0 : 1;
        if (mode == "core")
        {
            await CoreProbe.WorkAsync();
            return 0;
        }
        if (mode is "ipv4" or "ipv6")
        {
            await LoopbackProbe.ServeAsync(mode);
            return 0;
        }
        if (mode == "fixture")
        {
            Console.WriteLine("ready");
            Console.ReadLine();
            return 0;
        }
        var id = Guid.ParseExact(mode, "N");
        var session = ProbeMonitor.Session(id);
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
