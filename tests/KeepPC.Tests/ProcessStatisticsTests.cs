using KeepPC.Cli;
using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Windows;
using static KeepPC.Tests.HistoryTests;

namespace KeepPC.Tests;

public sealed class ProcessStatisticsTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private readonly Clock _clock = new();
    private readonly SampleHistory _history;

    public ProcessStatisticsTests()
    {
        _history = new(TimeSpan.FromSeconds(1), null, _clock);
    }

    private static ProcessLiveEntry Row(int pid, double? cpu, int started = 0) =>
        Sample(cpu, pid).Processes[0] with { Name = "worker", StartedAtUtc = Start.AddSeconds(started) };

    private void Add(int seconds, params ProcessLiveEntry[] rows)
    {
        _clock.Seconds += seconds;
        _history.Append(Sample(42, 8) with
        {
            CapturedAtUtc = Start.AddSeconds(_clock.Seconds),
            Elapsed = TimeSpan.FromSeconds(seconds),
            Processes = rows
        });
    }

    private ProcessReport Read(ProcessQuery query) => _history.ReadProcesses(query, CancellationToken.None)!;

    [Test]
    public async Task ReusedPidAndUnidentifiedLaunchesNeverBorrowValues()
    {
        Add(1, Row(7, 2), Row(8, 90), Row(9, null) with { StartedAtUtc = null });
        Add(1, Row(8, 70), Row(9, null) with { StartedAtUtc = null });
        _clock.Seconds += 9 * 3600;
        Add(1, Row(7, 50, 2));
        var query = new ProcessQuery(ProcessMetric.Cpu);
        var report = Read(query);
        await Assert.That(report.Rows.Length).IsEqualTo(5);
        var first = report.Rows.Single(row => row.Pid == 7 && row.StartedAtUtc == Start);
        await Assert.That(first.Peak).IsEqualTo(2d);
        await Assert.That(first.LastSequence).IsEqualTo(1L);
        await Assert.That(report.Rows.Count(row => row.Pid == 9)).IsEqualTo(2);
        var plot = Read(query with { Window = report.Window, Series = first.Anchor });
        await Assert.That(plot.Samples.Select(s => s.Value).ToArray()).IsEquivalentTo(new double?[] { 2, null, null });
        var snapshot = Read(query.At(report.SampleKey(1)));
        await Assert.That(snapshot.Rows.Length).IsEqualTo(3);
        await Assert.That(snapshot.Snapshot!.Select(p => p.Pid).ToArray()).IsEquivalentTo(new[] { 7, 8, 9 });
        await Assert.That(Read(query with { Seconds = 60 }).Rows.Single().Peak).IsEqualTo(50d);
    }

    [Test]
    public async Task MeanAndTotalsUseMeasuredIntervalsAndAvailableReadingsOnly()
    {
        Add(1, Row(7, 10));
        Add(9, Row(7, null));
        Add(3, Row(7, 30));
        Add(1, Row(7, 0));
        var row = Read(new(ProcessMetric.Cpu)).Rows.Single();
        await Assert.That(row.Measured).IsEqualTo(3);
        await Assert.That(row.Observed).IsEqualTo(4);
        await Assert.That(row.Average).IsEqualTo(20d);
        await Assert.That(row.Peak).IsEqualTo(30d);
        await Assert.That(row.PeakSequence).IsEqualTo(3L);
        await Assert.That(row.PeakAtUtc).IsEqualTo(Start.AddSeconds(13));
        await Assert.That(row.Total).IsEqualTo(8d);
    }

    [Test]
    public async Task SmallCounterDeltasSurvivePublicationAndDifferentCaptureIntervals()
    {
        var native = new ProcessSnapshot("Editor", 1, 4, 33, 5 << 20, 7 << 20,
            new(Start.ToFileTime(), 1, 1, 0, 0), default);
        var row = WindowsSampler.PublishProcess(11, ref native, "", false, (0.025, 0.03125, 0.125), 13, 8, null, null, null);
        _history.Append(Sample(1, 11) with { Processes = [row], ProcessCounterSeconds = 2 });
        await Assert.That(Read(new(ProcessMetric.Cpu)).Rows.Single().Total).IsEqualTo(0.004d);
        await Assert.That(Read(new(ProcessMetric.Read)).Rows.Single().Total).IsEqualTo(64d);
        await Assert.That(Read(new(ProcessMetric.Disk)).Rows.Single().Total).IsEqualTo(13d);
        await Assert.That(Read(new(ProcessMetric.Network)).Rows.Single().Total).IsEqualTo(1d);
    }

    [Test]
    [Arguments(ProcessMetric.Cpu, 5d, 0.8d)]
    [Arguments(ProcessMetric.WorkingSet, 10d, null)]
    [Arguments(ProcessMetric.Private, 20d, null)]
    [Arguments(ProcessMetric.Gpu, 0d, null)]
    [Arguments(ProcessMetric.Disk, 15d, 30d)]
    [Arguments(ProcessMetric.Network, 48d, 12d)]
    [Arguments(ProcessMetric.Receive, 16d, 4d)]
    [Arguments(ProcessMetric.Send, 32d, 8d)]
    [Arguments(ProcessMetric.Read, 1d, 2048d)]
    [Arguments(ProcessMetric.Write, 2d, 4096d)]
    [Arguments(ProcessMetric.Threads, 1d, null)]
    [Arguments(ProcessMetric.Handles, 2d, null)]
    public async Task SelectedMetricHasConsistentUnitsAndTotal(ProcessMetric metric, double mean, double? total)
    {
        Add(2, Row(7, 5) with
        {
            Gpu = new(0, ""),
            DiskBytesPerSec = 15,
            Traffic = new(16, 32),
            ReadKbPerSec = 1,
            HasWriteRate = true,
            WriteKbPerSec = 2
        });
        var report = Read(new(metric));
        await Assert.That(report.Rows.Single().Average).IsEqualTo(mean);
        await Assert.That(report.Rows.Single().Total).IsEqualTo(total);
        await Assert.That(report.TotalUnit != null).IsEqualTo(total.HasValue);
    }

    [Test]
    [Arguments(ProcessMetric.Gpu)]
    [Arguments(ProcessMetric.Network)]
    [Arguments(ProcessMetric.Receive)]
    [Arguments(ProcessMetric.Write)]
    [Arguments(ProcessMetric.Disk)]
    public async Task MissingDataDoesNotBecomeAZero(ProcessMetric metric)
    {
        Add(1, Row(7, null));
        var report = Read(new(metric));
        var row = report.Rows.Single();
        await Assert.That(row.PeakSequence).IsNull();
        await Assert.That(row.Average).IsNull();
        await Assert.That(row.Total).IsNull();
        await Assert.That(row.Measured).IsEqualTo(0);
    }

    [Test]
    public async Task GroupUsesSimultaneousValuesAndPreservesIncompleteSamples()
    {
        Add(1, Row(7, 20), Row(8, 1) with { Name = "WORKER" });
        Add(1, Row(7, 4), Row(8, 40));
        Add(1, Row(7, null), Row(8, 60));
        var query = new ProcessQuery(ProcessMetric.Cpu, ByName: true);
        var report = Read(query);
        var group = report.Rows.Single();
        await Assert.That(group.Pid).IsNull();
        await Assert.That(group.Peak).IsEqualTo(44d);
        await Assert.That(group.Average).IsEqualTo(32.5);
        await Assert.That(group.Measured).IsEqualTo(2);
        await Assert.That(group.Observed).IsEqualTo(3);
        var series = Read(query with { Window = report.Window, Series = group.Anchor });
        await Assert.That(series.Samples.Select(s => s.Value).ToArray()).IsEquivalentTo(new double?[] { 21, 44, null });
    }

    [Test]
    public async Task PipePinsSeriesAndRejectsExpiredOrForeignSamples()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), _clock);
        history.Append(Sample(3, 7));
        using var stop = new CancellationTokenSource();
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            var query = new ProcessQuery(ProcessMetric.Cpu, Pid: 7);
            var report = await host.ReadProcessesAsync(query, stop.Token);
            var key = report.SampleKey(1);
            var series = query with { Window = report.Window, Series = report.Rows.Single().Anchor };
            _clock.Seconds++;
            history.Append(Sample(90, 7));
            var plot = await host.ReadProcessesAsync(series, stop.Token);
            await Assert.That(plot.Samples.Single().Value).IsEqualTo(3d);
            var slice = await host.ReadProcessesAsync(query.At(key), stop.Token);
            await Assert.That(slice.Snapshot!.Single().CpuRate).IsEqualTo(3d);
            await Assert.That(ConsoleFormatter.ToJson(slice)).Contains("PeakAtUtc");
            _clock.Seconds++;
            foreach (var request in new[] { series, query.At(key), query.At($"{Guid.NewGuid():N}/2") })
                await Assert.That(() => host.ReadProcessesAsync(request, stop.Token)).Throws<InvalidOperationException>();
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    [Test]
    [Arguments("--processes --top 2")]
    [Arguments("--by-name")]
    [Arguments("--metric cpu")]
    [Arguments("--processes --metric unknown")]
    [Arguments("--processes --metric 3")]
    public async Task CliRejectsAmbiguousQueries(string options)
    {
        await Assert.That(() => MonitorCommand.RunAsync(("history " + options).Split(' '))).Throws<ArgumentException>();
    }
}
