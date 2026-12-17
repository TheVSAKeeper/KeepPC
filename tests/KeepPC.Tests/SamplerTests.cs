using KeepPC.Cli.Collectors;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class SamplerTests
{
    [Test]
    public async Task StopAndRestart()
    {
        using var stop = new CancellationTokenSource();
        using var samples = WindowsSampler.Observe(TimeSpan.FromMilliseconds(20), stop.Token).GetEnumerator();
        await Assert.That(samples.MoveNext()).IsTrue();
        var first = samples.Current;
        await Assert.That(first.Processes.Any(p => p.Pid == Environment.ProcessId && p.HasCpuRate == true && p.Threads > 0)).IsTrue();
        await stop.CancelAsync();
        await Assert.That(samples.MoveNext()).IsFalse();
        var restarted = WindowsSampler.Observe(TimeSpan.FromMilliseconds(20), CancellationToken.None).First();
        await Assert.That(restarted.Elapsed > TimeSpan.Zero).IsTrue();
    }

    [Test]
    public async Task TimeoutOwnChild()
    {
        var result = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "ping.exe"),
            ["-t", "127.0.0.1"], 0);
        await Assert.That(result.TimedOut && result.StdErr == "Timed out").IsTrue();
    }

    [Test]
    public async Task CoreHasNoPlatformDependencies()
    {
        var references = typeof(Core.Diagnostics).Assembly.GetReferencedAssemblies();
        await Assert.That(references.Any(r => r.Name!.StartsWith("KeepPC.", StringComparison.Ordinal) ||
            r.Name.StartsWith("Presentation", StringComparison.Ordinal) || r.Name == "WindowsBase")).IsFalse();
    }
}
