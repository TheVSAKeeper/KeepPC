using System.Text;
using KeepPC.Cli;
using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class HistoryTests
{
    internal sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    internal static LiveSample Sample(double? cpu, int pid) =>
        new(DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(1), new(cpu, null, null, 8),
            new(32, 12, 20, 40, 12, null, null), [],
            [new ProcessLiveEntry(pid, 0, "test", "", true, cpu ?? 0, 10, 20, 2, 1, 0, 0, 0, 0)
                { HasCpuRate = cpu.HasValue, HasReadRate = true, HasWriteRate = false }], null, null);

    [Test]
    [Arguments(0)]
    [Arguments(30)]
    public async Task HistoryOutputPreservesUtf8JsonAndLineEnding(int count)
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), clock);
        var sample = Sample(2, 1);
        var process = sample.Processes.Single() with { Name = "Редактор", Traffic = new(1, 2, NetworkRole.ManualRelay) };
        for (var i = 0; i < count; i++)
        {
            history.Append(sample with { Processes = [process] });
            clock.Seconds++;
        }
        var report = history.Read(new(0, 3, 0));
        using var output = new MemoryStream();
        ConsoleFormatter.WriteHistory(output, report);
        var expected = Encoding.UTF8.GetBytes(ConsoleFormatter.ToJson(report) + Environment.NewLine);
        await Assert.That(output.ToArray().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task HistoricalRankingsKeepTieOrderAndCanRecoverProcessesOutsideTop()
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), clock);
        var sample = Sample(2, 1);
        var entries = new[] { 4, 3, 2, 1 }.Select(pid => sample.Processes[0] with
        {
            Pid = pid,
            PrivateMemoryMb = pid == 1 ? 21 : 20,
            TotalWriteGb = pid == 2 ? 99 : 0
        }).ToArray();
        history.Append(sample with { Processes = entries });
        clock.Seconds++;
        history.Append(Sample(42, 2));
        var report = history.Read(new(0, 2, 0));
        await Assert.That(report.Samples[0].TopMemory.Select(p => p.Pid).SequenceEqual([1, 4])).IsTrue();
        await Assert.That(report.Samples[0].TopCpu.Select(p => p.Pid).SequenceEqual([4, 3])).IsTrue();
        await Assert.That(report.Samples[0].Anomalies.Single().Category).IsEqualTo("ProcessWrite");
        var filtered = history.Read(new(0, 1, 2));
        await Assert.That(filtered.Samples[0].TopMemory.Single()).IsEqualTo(entries[2]);
        await Assert.That(filtered.Samples[0].ProcessCount).IsEqualTo(4);
        await Assert.That(filtered.Samples[1].TopMemory.Single().CpuRate).IsEqualTo(42d);
        await Assert.That(history.Read(new(0, 1, 3)).Samples[0].Anomalies.Count).IsEqualTo(0);
        clock.Seconds = 4;
        var empty = history.Read(new(0, 1, 0), latestOnly: true);
        await Assert.That(empty.LatestProcesses).IsNull();
        await Assert.That(empty.Samples.Count).IsEqualTo(0);
        await Assert.That(filtered.Samples[0].TopMemory.Single()).IsEqualTo(entries[2]);
    }

    [Test]
    public async Task OnlyLiveViewReceivesFullProcessListBeyondTop()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), new Clock());
        var first = Sample(2, 1) with { Activity = new Dictionary<int, ProcessActivity> { [1] = new(false, 0, 3) } };
        history.Append(first with { Processes = [first.Processes.Single(), Sample(3, 2).Processes.Single()] });
        var query = new HistoryQuery(0, 1, 0);
        var live = history.Read(query, latestOnly: true);
        await Assert.That(live.Samples.Single().TopMemory.Count).IsEqualTo(1);
        await Assert.That(live.WindowActivity![1].Power).IsEqualTo(0d);
        await Assert.That(history.Read(query).WindowActivity).IsNull();
        await Assert.That(history.Read(query, fullLatestMemory: true).WindowActivity![1].Trend).IsEqualTo(3d);
        await Assert.That(live.LatestProcesses!.Count).IsEqualTo(2);
        await Assert.That(history.Read(query).LatestProcesses).IsNull();
        await Assert.That(history.Read(query with { Pid = 1 }, latestOnly: true).LatestProcesses).IsNull();
    }

    [Test]
    public async Task ResourceRankingsUseAllProcessesAndRespectPid()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), new Clock());
        var sample = Sample(2, 1);
        var first = sample.Processes.Single() with
        {
            DiskBytesPerSec = 20,
            Gpu = new(70, "Copy") { Adapters = new() { ["a"] = 70, ["b"] = 10 } }
        };
        var second = first with
        {
            Pid = 2,
            DiskBytesPerSec = 0,
            NetworkBitsPerSec = 80,
            Gpu = new(30, "3D") { Adapters = new() { ["b"] = 30 } }
        };
        history.Append(sample with
        {
            Processes = [first, second],
            Devices = new([], [new("a", 70, null), new("b", 30, null, Hardware: true), new("skip", 0, null, Hardware: false)])
        });
        var point = history.Read(new(0, 1, 0)).Samples.Single();
        await Assert.That(point.TopDisk.Single().Pid).IsEqualTo(1);
        await Assert.That(point.TopNetwork.Single().Pid).IsEqualTo(2);
        await Assert.That(point.TopGraphics["a"].Single().Pid).IsEqualTo(1);
        await Assert.That(point.TopGraphics["b"].Single().Pid).IsEqualTo(2);
        await Assert.That(point.TopGraphics.ContainsKey("skip")).IsFalse();
        var single = history.Read(new(0, 1, 1)).Samples.Single();
        await Assert.That(single.TopNetwork.Count).IsEqualTo(0);
        await Assert.That(single.NetworkProcesses.Single().NetworkBitsPerSec).IsNull();
        var absent = history.Read(new(0, 1, 42)).Samples.Single();
        await Assert.That(absent.NetworkProcesses).IsEmpty();
        await Assert.That(absent.TopGraphics["a"]).IsEmpty();
        await Assert.That(absent.ProcessCount).IsEqualTo(2);
    }

    [Test]
    [Arguments(1)]
    [Arguments(7)]
    [Arguments(60)]
    public async Task IrregularSamplingMatchesRetentionWindow(int retention)
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(retention), clock);
        var timestamps = new List<long>();
        var random = new Random(7950);
        for (var step = 0; step < 200; step++)
        {
            clock.Seconds += random.Next(5);
            if (random.Next(3) != 0)
            {
                history.Append(Sample(10, 7));
                timestamps.Add(clock.Seconds);
            }

            var window = random.Next(retention + 2);
            var report = history.Read(new HistoryQuery(window, 1, 0));
            var cutoff = clock.Seconds - (window == 0 ? retention : Math.Min(window, retention));
            var expected = timestamps.Select((time, index) => (time, index))
                .Where(entry => entry.time > cutoff).Select(entry => entry.index + 1L);
            await Assert.That(report.Samples.Select(point => point.Sequence).SequenceEqual(expected)).IsTrue();
            await Assert.That(report.LastSequence).IsEqualTo((long)timestamps.Count);
            var live = history.Read(new HistoryQuery(0, 1, 0), latestOnly: true);
            bool available = timestamps.Count > 0 && timestamps[^1] > clock.Seconds - retention;
            await Assert.That(live.Samples.SingleOrDefault()?.Sequence).IsEqualTo(available ? (long?)timestamps.Count : null);
            await Assert.That(report.LatestAvailableUtc).IsEqualTo(live.Samples.SingleOrDefault()?.CapturedAtUtc);
        }
    }

    [Test]
    public async Task HistoryUsesMonotonicAgeAndKeepsReaderSnapshots()
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), clock);
        var all = new HistoryQuery(0, 1, 0);
        history.Append(Sample(80, 7));
        clock.Seconds = 2;
        history.Append(Sample(null, 8));
        var both = history.Read(all);
        await Assert.That(both.SelectSample(both.SampleKey(1)).Samples.Single().Sequence).IsEqualTo(1L);
        await Assert.That(history.Read(all, latestOnly: true).Samples.Single().Sequence).IsEqualTo(2L);
        var latest = history.Read(new HistoryQuery(1, 1, 0)).Samples.Single();
        await Assert.That(latest.TopCpu.Count + latest.TopIo.Count).IsEqualTo(0);
        await Assert.That(latest.TopMemory.Single().Pid).IsEqualTo(8);
        await Assert.That(history.Read(new HistoryQuery(0, 1, 7)).Samples[^1].TopMemory.Count).IsEqualTo(0);
        clock.Seconds = 3;
        await Assert.That(history.Read(all).Samples.Single().Sequence).IsEqualTo(2L);
        clock.Seconds = 5;
        await Assert.That(history.Read(all).Samples.Count).IsEqualTo(0);
        await Assert.That(() => history.Read(all).SelectSample(both.SampleKey(1))).Throws<InvalidOperationException>();
        await Assert.That(both.Samples.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments(-1)]
    [Arguments(1)]
    public async Task ClockChangeDoesNotMovePausedSelection(int hours)
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), clock);
        var dashboard = new Wpf.ViewModels.DashboardViewModel(new ShellTests.ClipboardDouble(), new());
        var sample = Sample(10, 7);
        history.Append(sample);
        dashboard.Display(history.Read(new(0, 3, 0)));
        dashboard.Seek(0);
        clock.Seconds = 2;
        history.Append(sample with { CapturedAtUtc = sample.CapturedAtUtc.AddHours(hours) });
        dashboard.Display(history.Read(new(1, 3, 0)));
        await Assert.That(dashboard.CanCopy).IsTrue();
        clock.Seconds = 3;
        dashboard.Display(history.Read(new(1, 3, 0)));
        await Assert.That(dashboard.CanCopy).IsFalse();
        dashboard.TogglePauseCommand.Execute(null);
        await Assert.That(dashboard.Chart!.Values.Count).IsEqualTo(1);
        clock.Seconds = 5;
        dashboard.Display(history.Read(new(0, 3, 0)));
        await Assert.That(dashboard.CanCopy).IsFalse();
    }

    [Test]
    public async Task IdleKeepsItsMeasurementWithoutTakingCpuSlotsOrPeaks()
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), clock);
        var sample = Sample(5, 4);
        var system = sample.Processes.Single() with { Name = "System" };
        var idle = system with { Pid = 0, Name = "Idle", CpuPct = 95 };
        history.Append(sample with { Processes = [idle, system] });
        var query = new HistoryQuery(0, 1, 0);
        var live = history.Read(query, latestOnly: true).Samples.Single();
        await Assert.That(live.TopCpu.Single().Pid).IsEqualTo(4);
        await Assert.That(live.ProcessCount).IsEqualTo(2);
        await Assert.That(live.Cpu.ProcessorTimePct).IsEqualTo(5d);

        clock.Seconds++;
        history.Append(Sample(40, 42));
        var report = history.Read(query);
        await Assert.That(report.Samples[0].TopCpu.Single().Pid).IsEqualTo(4);
        await Assert.That(report.Samples[0].TopMemory.Single().CpuRate).IsEqualTo(95d);
        foreach (var peaks in new[] { report.Peaks(), history.ReadPeaks(query, CancellationToken.None) })
            await Assert.That(peaks.Samples.Single(p => p.PeakMetrics.Contains("ProcessCPU")).Sequence).IsEqualTo(2L);
    }

    [Test]
    public async Task PeakKeepsEarlierProcessAfterExit()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), new Clock());
        history.Append(Sample(1, 100));
        history.Append(Sample(92, 200));
        history.Append(Sample(2, 300));
        var peaks = history.Read(new HistoryQuery(0, 1, 0)).Peaks();
        await Assert.That(peaks.Samples.Any(p => p.TopCpu.Single().Pid == 200)).IsTrue();
        await Assert.That(peaks.Samples.Single(p => p.Sequence == 2).PeakMetrics.Contains("CPU")).IsTrue();
        await Assert.That(peaks.Samples.Any(p => p.TopCpu.Single().Pid == 300)).IsFalse();
    }

    [Test]
    [Arguments("5m", 300)]
    [Arguments("1h", 3600)]
    [Arguments("30s", 30)]
    public async Task Period(string value, int expected)
    {
        await Assert.That(MonitorCommand.ParseDuration(value)).IsEqualTo(expected);
    }

    [Test]
    public async Task RecordedIntervalRoundTripsThroughPipe()
    {
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), new Clock());
        history.Append(Sample(42, 100));
        var query = new HistoryQuery(0, 1, 100);
        using var stop = new CancellationTokenSource();
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            var report = await host.ReadAsync(query, stop.Token);
            var point = report.Samples.Single();
            await Assert.That(point.TopCpu.Single().CpuPct).IsEqualTo(42d);
            await Assert.That(point.Cpu.ProcessorUtilityPct).IsNull();
            await Assert.That(report.LastSequence).IsEqualTo(1L);
            await Assert.That(report.SessionId).IsEqualTo(history.Read(query).SessionId);
            await Assert.That(report.SupportsWindowQuery).IsTrue();
            var sample = Sample(1, 1);
            var entries = Enumerable.Range(1, 10).Select(i => sample.Processes[0] with { Pid = i, PrivateMemoryMb = i }).ToArray();
            history.Append(sample with { Processes = entries });
            history.Append(sample with { Processes = entries, Activity = new Dictionary<int, ProcessActivity> { [1] = new(true, 4, 5) } });
            var wire = history.Read(new(0, 3, 0), fullLatestMemory: true);
            await Assert.That(wire.Samples[^2].TopMemory.Count).IsEqualTo(3);
            await Assert.That(wire.Samples[^1].TopCpu.Count).IsEqualTo(3);
            bool[] modes = [true, false];
            foreach (bool compact in modes)
            {
                var expanded = await host.ReadForWindowAsync(2, compact, stop.Token, 5);
                await Assert.That(expanded.Samples[^1].TopCpu.Count).IsEqualTo(5);
                await Assert.That(expanded.LatestProcesses!.Count).IsEqualTo(10);
                var window = await host.ReadForWindowAsync(2, compact, stop.Token);
                await Assert.That(window.WindowActivity?[1].Power).IsEqualTo(compact ? 4d : null);
                await Assert.That(window.LatestProcesses!.Single(p => p.Pid == 1).PrivateMemoryMb).IsEqualTo(1d);
                await Assert.That(window.Samples[^1].TopMemory.Select(p => p.Pid).SequenceEqual([10, 9, 8])).IsTrue();
                await Assert.That(window.Samples.All(p => p.TopCpu.Count <= 3)).IsTrue();
            }
            var unbounded = await host.ReadAsync(new(0, int.MaxValue, 0), stop.Token);
            await Assert.That(unbounded.WindowActivity).IsNull();
            await Assert.That(unbounded.Samples[^2].TopCpu.Count).IsEqualTo(10);
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    public async Task PeaksIgnoreIncompleteProcessRates()
    {
        var report = ShellTests.Report(Guid.NewGuid(), 1, 2);
        var process = Sample(2, 1).Processes.Single() with { ReadKbPerSec = 12, HasWriteRate = true };
        var incomplete = process with { CpuPct = 99, HasCpuRate = false, ReadKbPerSec = 200, HasWriteRate = false };
        var peaks = (report with
        {
            Samples = [report.Samples[0] with { TopIo = [process], TopCpu = [process] },
                report.Samples[1] with { TopIo = [incomplete], TopCpu = [incomplete] }]
        }).Peaks();
        var metrics = peaks.Samples.Single(p => p.Sequence == 1).PeakMetrics;
        await Assert.That(metrics.Contains("ProcessIO") && metrics.Contains("ProcessCPU")).IsTrue();
    }

    [Test]
    public async Task OwnerWithoutPipeReportsWaitingAndHonorsCancellation()
    {
        var name = $"KeepPC-tests-{Guid.NewGuid():N}";
        using var owner = new Mutex(false, name);
        using var stop = new CancellationTokenSource();
        var host = new MonitorSession(name);
        await Assert.That(() => host.ReadAsync(new(0, 1, 0), stop.Token, stop.Cancel)).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task InvalidResponseCannotBreakOtherClientsOrShutdown()
    {
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), clock);
        history.Append(Sample(double.NaN, 1));
        using var stop = new CancellationTokenSource();
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            await Assert.That(() => host.ReadAsync(new(0, 1, 0), stop.Token)).Throws<System.Text.Json.JsonException>();
            clock.Seconds = 60;
            history.Append(Sample(42, 2));
            var report = await host.ReadAsync(new(0, 1, 0), stop.Token);
            await Assert.That(report.Samples.Single().Cpu.ProcessorTimePct).IsEqualTo(42d);
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    public async Task TwoReadersAndRestart()
    {
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        var query = new HistoryQuery(0, 1, 0);
        var period = TimeSpan.FromHours(1);
        using var stop = new CancellationTokenSource();
        var run = host.RunAsync(period, period, null, stop.Token);
        Guid first;
        try
        {
            var results = await Task.WhenAll(host.ReadAsync(query, stop.Token), host.ReadAsync(query, stop.Token));
            first = results[0].SessionId;
            await Assert.That(results[1].SessionId).IsEqualTo(first);
            await Assert.That(results[0].LastSequence).IsEqualTo(0L);
            await Assert.That(() => host.RunAsync(period, period, null, stop.Token)).Throws<MonitorBusyException>();
        }
        finally
        {
            await stop.CancelAsync();
            await run;
        }

        await Assert.That(() => host.ReadAsync(query, CancellationToken.None)).Throws<InvalidOperationException>();
        using var next = new CancellationTokenSource();
        var restarted = host.RunAsync(period, period, null, next.Token);
        try
        {
            var result = await host.ReadAsync(query, next.Token);
            await Assert.That(result.SessionId).IsNotEqualTo(first);
            await Assert.That(result.Samples.Count).IsEqualTo(0);
        }
        finally
        {
            await next.CancelAsync();
            await restarted;
        }
    }
}
