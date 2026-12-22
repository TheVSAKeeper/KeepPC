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
    public async Task SamplerReportsOnlyMeasuredCalls()
    {
        var observer = new Observer();
        byte[]? buffer = null;
        var processes = ProcessAccounting.Read(ref buffer, null, observer: observer);
        await Assert.That(processes.ContainsKey(Environment.ProcessId) && observer.Queries > 1 &&
            observer.ParsedBytes is [> 0] && observer.ParsedBytes[0] <= buffer!.Length).IsTrue();
        observer = new Observer();
        var sample = WindowsSampler.Observe(TimeSpan.FromMilliseconds(20), CancellationToken.None,
            "Probe-" + Guid.NewGuid().ToString("N"), observer).First();
        var stages = Enum.GetValues<SamplerStage>().Skip(1).Append(SamplerStage.None);
        await Assert.That(observer.Stages.SequenceEqual(stages) && observer.Queries >= 1 &&
            observer.ParsedBytes is [> 0] && observer.Cpu == 1 && observer.Adapters == sample.Devices.Graphics.Count).IsTrue();
        var sensors = sample.PhysicalDisks.Where(d => d.MediaType == "SSD" || d.BusType == "NVMe");
        await Assert.That(observer.Disks.Select(d => d.Available).SequenceEqual(sensors.Select(d => d.TemperatureC.HasValue)) &&
            observer.Disks.All(d => !d.Available || (d.Error == 0 && d.QueryMs >= 0))).IsTrue();
    }

    private sealed class Observer : ISamplerObserver
    {
        internal List<SamplerStage> Stages { get; } = [];
        internal List<int> ParsedBytes { get; } = [];
        internal List<DiskTiming> Disks { get; } = [];
        internal int Queries { get; private set; }
        internal int Cpu { get; private set; }
        internal int Adapters { get; private set; }

        public void Begin(SamplerStage stage) => Stages.Add(stage);
        public void ProcessQuery(TimeSpan elapsed) => Queries++;
        public void ProcessParse(int bytes, TimeSpan elapsed) => ParsedBytes.Add(bytes);
        public void ProcessorTemperature(TimeSpan elapsed) => Cpu++;
        public void GraphicsAdapter(TimeSpan elapsed) => Adapters++;
        public void DiskTemperature(DiskTiming timing) => Disks.Add(timing);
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
