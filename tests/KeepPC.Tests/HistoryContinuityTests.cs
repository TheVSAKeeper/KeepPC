using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class HistoryContinuityTests
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Retention = TimeSpan.FromSeconds(10);
    private static readonly HistoryQuery Query = new(0, 3, 0);

    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private static LiveSample Sample(DateTimeOffset captured, int interval) =>
        new(captured, TimeSpan.FromSeconds(interval), new(10, null, null, 8),
            new(32, 12, 20, 40, 12, null, null), [],
            [new(10, 0, "private-process", "", false, 1, 1, 1, null, 1, 0, 0, 0, 0)], null, null)
        {
            Devices = new([new("adapter", 10, 20, LocalAddress: "10.11.12.13")], [])
        };

    [Test]
    public async Task RoundTripPreservesIntervalsKeysAndMonotonicAge()
    {
        var clock = new Clock { Seconds = 20 };
        var old = new SampleHistory(Period, Retention, clock);
        var captured = DateTimeOffset.UtcNow;
        old.Append(Sample(captured, 2));
        clock.Seconds = 22;
        old.Append(Sample(captured.AddHours(-2), 3));
        var before = old.Read(Query);
        var boot = Guid.NewGuid();
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Info.FullName, "checkpoint.json");
        await old.Capture("test", boot).SaveAsync(path);
        string contents = await File.ReadAllTextAsync(path);
        await Assert.That(contents.Contains("private-process", StringComparison.Ordinal)).IsFalse();
        await Assert.That(contents.Contains("10.11.12.13", StringComparison.Ordinal)).IsFalse();

        clock.Seconds = 26;
        var resumed = new SampleHistory(Period, Retention, clock);
        await HistoryCheckpoint.RestoreAsync(path, resumed, "test", boot, CancellationToken.None);
        await Assert.That(File.Exists(path)).IsFalse();
        var restored = resumed.Read(Query);
        await Assert.That(restored.Samples.Select(p => p.Elapsed.TotalSeconds).SequenceEqual([2d, 3d])).IsTrue();
        await Assert.That(restored.Samples.All(p => p.IsRestored && p.ProcessCount == 1)).IsTrue();
        await Assert.That(restored.Samples[1].CapturedAtUtc).IsEqualTo(captured.AddHours(-2));
        await Assert.That(restored.SelectSample(before.SampleKey(2)).Samples.Single().Sequence).IsEqualTo(2L);
        var exact = Query with { Sample = SampleId.Parse(before.SampleKey(2)) };
        await Assert.That(resumed.Read(exact).Samples.Single().IsRestored).IsTrue();
        await Assert.That(resumed.Read(Query with { Sample = new(restored.SessionId, 2) }).Samples).IsEmpty();
        await Assert.That(resumed.Read(new(5, 3, 0)).Samples.Single().Sequence).IsEqualTo(2L);

        clock.Seconds = 28;
        resumed.Append(Sample(captured.AddHours(3), 1));
        var report = resumed.Read(Query);
        var latest = report.Samples[^1];
        await Assert.That(latest.StartsCollectorRun && !latest.IsRestored).IsTrue();
        await Assert.That(latest.Elapsed).IsEqualTo(Period);
        await Assert.That(latest.SessionElapsed - report.Samples[1].SessionElapsed).IsEqualTo(TimeSpan.FromSeconds(6));
        await Assert.That(report.SampleKey(latest)).IsNotEqualTo(before.SampleKey(2));
        await Assert.That(latest.Sequence).IsEqualTo(3L);
        var format = HistoryJsonContext.Default.HistoryReport;
        await Assert.That(JsonSerializer.Serialize(resumed.ReadPeaks(Query, CancellationToken.None), format))
            .IsEqualTo(JsonSerializer.Serialize(report.Peaks(), format));
        clock.Seconds = 30;
        await Assert.That(resumed.Read(Query).Samples[0].Sequence).IsEqualTo(2L);
    }

    [Test]
    public async Task SingleSampleRequestRanksOnlyTheExactPointAndHonorsBothWindows()
    {
        var clock = new Clock();
        var history = new SampleHistory(Period, Retention, clock);
        var sample = Sample(DateTimeOffset.UnixEpoch, 1);
        history.Append(sample with { Processes = [sample.Processes[0], sample.Processes[0] with { Pid = 20 }] });
        var before = history.Read(Query);
        var key = before.SampleKey(1);
        clock.Seconds = 2;
        history.Append(sample with { Cpu = sample.Cpu with { ProcessorTimePct = double.NaN } });
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        using var stop = new CancellationTokenSource();
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            var report = await host.ReadSampleAsync(new(3, 1, 20), key, stop.Token);
            var point = report.Samples.Single();
            await Assert.That(point.TopMemory.Single().Pid).IsEqualTo(20);
            await Assert.That(point.ProcessCount).IsEqualTo(2);
            await Assert.That(report.LastSequence).IsEqualTo(2L);
            await Assert.That(report.SampleKey(point)).IsEqualTo(key);
            await Assert.That(report.LatestProcesses).IsNull();
            await Assert.That(report.WindowActivity).IsNull();
            await Assert.That(() => host.ReadSampleAsync(new(2, 1, 0), key, stop.Token)).Throws<InvalidOperationException>();
            await Assert.That(() => host.ReadSampleAsync(Query, $"{Guid.NewGuid():N}/1", stop.Token)).Throws<InvalidOperationException>();
            await Assert.That(() => host.ReadSampleAsync(Query, $"{before.SessionId:N}/01", stop.Token)).Throws<InvalidOperationException>();
            clock.Seconds = 10;
            await Assert.That(() => host.ReadSampleAsync(Query, key, stop.Token)).Throws<InvalidOperationException>();
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    [Arguments(0, 0)]
    [Arguments(2, 10)]
    [Arguments(1, 99)]
    public async Task CollectorPeaksMatchTheFilteredHistory(int seconds, int pid)
    {
        var clock = new Clock();
        var history = new SampleHistory(Period, Retention, clock);
        for (int i = 0; i < 4; i++)
        {
            clock.Seconds = i;
            var sample = Sample(DateTimeOffset.UnixEpoch.AddSeconds(i), 1);
            var row = sample.Processes[0] with { CpuPct = i, HasCpuRate = true };
            history.Append(sample with { Processes = [row, row with { Pid = 20, CpuPct = 5 - i }] });
        }
        var query = new HistoryQuery(seconds, 1, pid);
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        using var stop = new CancellationTokenSource();
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            var expected = (await host.ReadAsync(query, stop.Token)).Peaks();
            var actual = await host.ReadPeaksAsync(query, stop.Token);
            var format = HistoryJsonContext.Default.HistoryReport;
            await Assert.That(JsonSerializer.Serialize(actual, format)).IsEqualTo(JsonSerializer.Serialize(expected, format));
            await Assert.That(actual.LatestProcesses).IsNull();
            await Assert.That(actual.WindowActivity).IsNull();
            clock.Seconds += 10;
            await Assert.That((await host.ReadPeaksAsync(query, stop.Token)).Samples).IsEmpty();
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    [Arguments("sample")]
    [Arguments("peaks")]
    [Arguments("batches")]
    public async Task OlderCollectorReceivesOriginalQueryAfterRejectingTheExtension(string requestKind)
    {
        string name = $"KeepPC-tests-{Guid.NewGuid():N}";
        using var owner = new Mutex(false, name);
        var history = new SampleHistory(Period, Retention, new Clock());
        history.Append(Sample(DateTimeOffset.UnixEpoch, 1));
        history.Append(Sample(DateTimeOffset.UnixEpoch.AddSeconds(1), 1));
        var query = new HistoryQuery(30, 2, 10);
        var full = history.Read(query);
        var host = new MonitorSession(name);
        using var stop = new CancellationTokenSource();
        async Task ServeOlderCollectorAsync()
        {
            var request = new byte[12];
            await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(stop.Token);
            await pipe.ReadExactlyAsync(request, stop.Token);
            await Assert.That(BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(8)) < -1).IsTrue();
            pipe.Disconnect();
            await pipe.WaitForConnectionAsync(stop.Token);
            await pipe.ReadExactlyAsync(request, stop.Token);
            await Assert.That(BinaryPrimitives.ReadInt32LittleEndian(request)).IsEqualTo(query.Seconds);
            await Assert.That(BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(4))).IsEqualTo(query.Top);
            await Assert.That(BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(8))).IsEqualTo(query.Pid);
            await JsonSerializer.SerializeAsync(pipe, full, HistoryJsonContext.Default.HistoryReport, stop.Token);
        }

        try
        {
            var server = ServeOlderCollectorAsync();
            var client = requestKind switch
            {
                "sample" => host.ReadSampleAsync(query, full.SampleKey(1), stop.Token),
                "peaks" => host.ReadPeaksAsync(query, stop.Token),
                _ => host.ReadBatchesAsync(query, stop.Token).SingleAsync().AsTask()
            };
            await server;
            var expected = requestKind switch
            {
                "sample" => full.SelectSample(full.SampleKey(1)),
                "peaks" => full.Peaks(),
                _ => full
            };
            var format = HistoryJsonContext.Default.HistoryReport;
            await Assert.That(JsonSerializer.Serialize(await client, format)).IsEqualTo(JsonSerializer.Serialize(expected, format));
        }
        finally { await stop.CancelAsync(); }
    }

    [Test]
    [Arguments(0, 0)]
    [Arguments(1, 10)]
    [Arguments(47, 0)]
    [Arguments(47, 99)]
    public async Task BatchExportMatchesTheWholeJsonDocument(int count, int pid)
    {
        var history = new SampleHistory(Period, Retention, new Clock());
        var query = new HistoryQuery(0, 1, pid);
        var sample = Sample(DateTimeOffset.UnixEpoch, 1);
        var process = sample.Processes[0] with { Name = "Редактор", Traffic = new(3, 5, NetworkRole.ManualRelay) };
        for (int i = 0; i < count; i++)
            history.Append(sample with { CapturedAtUtc = sample.CapturedAtUtc.AddSeconds(i), Processes = [process] });
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        using var stop = new CancellationTokenSource();
        var server = host.ServeAsync(history, stop.Token);
        try
        {
            var report = await host.ReadAsync(query, stop.Token);
            var expected = Encoding.UTF8.GetBytes(ConsoleFormatter.ToJson(report) + Environment.NewLine);
            using var output = new MemoryStream();
            await HistoryExport.WriteAsync(output, host.ReadBatchesAsync(query, stop.Token), stop.Token);
            await Assert.That(output.ToArray().SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    public async Task ExportHeaderDoesNotRetainTheFirstBatch()
    {
        // Keep the original batch off this stack while checking the export's references.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static (HistoryExport Export, WeakReference<HistoryPoint> First) StartExport()
        {
            var history = new SampleHistory(Period, Retention, new Clock());
            history.Append(Sample(DateTimeOffset.UnixEpoch, 1));
            var batch = history.Read(Query);
            return (new HistoryExport(batch, AsyncEnumerable.Empty<HistoryPoint>()), new(batch.Samples[0]));
        }

        var (export, first) = StartExport();
        GC.Collect();
        bool retained = first.TryGetTarget(out _);
        GC.KeepAlive(export);
        await Assert.That(retained).IsFalse();
    }

    [Test]
    [Arguments("changed")]
    [Arguments("repeated")]
    [Arguments("incomplete")]
    [Arguments("missing-first")]
    [Arguments("missing-all")]
    public async Task BrokenBatchSequenceCannotCompleteTheExport(string defect)
    {
        var history = new SampleHistory(Period, Retention, new Clock());
        history.Append(Sample(DateTimeOffset.UnixEpoch, 1));
        history.Append(Sample(DateTimeOffset.UnixEpoch.AddSeconds(1), 1));
        var full = history.Read(Query);
        var first = full with { Samples = [full.Samples[0]] };
        var second = full with { Samples = [full.Samples[1]] };
        HistoryReport[] response = defect switch
        {
            "changed" => [first, second with { SessionId = Guid.NewGuid() }],
            "repeated" => [first, first, second],
            "missing-first" => [second],
            "missing-all" => [full with { Samples = [] }],
            _ => [first]
        };
        var name = $"KeepPC-tests-{Guid.NewGuid():N}";
        var host = new MonitorSession(name);
        using var output = new MemoryStream();
        using var stop = new CancellationTokenSource();
        async Task ReplyAsync()
        {
            await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(stop.Token);
            await pipe.ReadExactlyAsync(new byte[12], stop.Token);
            await pipe.WriteAsync(new byte[] { 1 }, stop.Token);
            await pipe.ReadExactlyAsync(new byte[sizeof(int)], stop.Token);
            await JsonSerializer.SerializeAsync(pipe, response, HistoryJsonContext.Default.HistoryBatches, stop.Token);
        }

        var server = ReplyAsync();
        await Assert.That(() => HistoryExport.WriteAsync(output, host.ReadBatchesAsync(Query, stop.Token), stop.Token))
            .Throws<InvalidDataException>();
        await server;
    }

    [Test]
    public async Task BatchExportPinsOneWindowAndHonorsCancellation()
    {
        var clock = new Clock();
        var history = new SampleHistory(Period, Retention, clock);
        var sample = Sample(DateTimeOffset.UnixEpoch, 1);
        for (int i = 0; i < 120; i++) history.Append(sample);
        var full = history.Read(Query);
        using var stop = new CancellationTokenSource();
        using var interrupted = history.ReadBatches(Query, stop.Token).GetEnumerator();
        await Assert.That(interrupted.MoveNext()).IsTrue();
        await stop.CancelAsync();
        await Assert.That(() => interrupted.MoveNext()).Throws<OperationCanceledException>();

        var sequences = new List<long>();
        foreach (var batch in history.ReadBatches(Query, CancellationToken.None))
        {
            if (sequences.Count == 0)
            {
                await Assert.That(batch.Samples.Count).IsLessThan(full.Samples.Count);
                clock.Seconds = 11;
                history.Append(sample);
            }
            await Assert.That(batch.LastSequence).IsEqualTo(full.LastSequence);
            await Assert.That(batch.OldestAvailableSequence).IsEqualTo(full.OldestAvailableSequence);
            await Assert.That(batch.LatestProcesses).IsNull();
            await Assert.That(batch.WindowActivity).IsNull();
            sequences.AddRange(batch.Samples.Select(p => p.Sequence));
        }
        await Assert.That(sequences.SequenceEqual(full.Samples.Select(p => p.Sequence))).IsTrue();
        await Assert.That(history.Read(Query).Samples.Single().Sequence).IsEqualTo(121L);
    }

    [Test]
    [Arguments("truncated")]
    [Arguments("version")]
    [Arguments("boot")]
    [Arguments("owner")]
    [Arguments("sequence")]
    [Arguments("future")]
    [Arguments("overflow")]
    public async Task InvalidCheckpointDoesNotInstallAnyHistory(string defect)
    {
        var clock = new Clock { Seconds = 20 };
        var old = new SampleHistory(Period, Retention, clock);
        old.Append(Sample(DateTimeOffset.UtcNow, 1));
        clock.Seconds++;
        old.Append(Sample(DateTimeOffset.UtcNow, 1));
        var boot = Guid.NewGuid();
        var checkpoint = old.Capture("test", boot);
        checkpoint = defect switch
        {
            "version" => checkpoint with { Version = 0 },
            "boot" => checkpoint with { Boot = Guid.NewGuid() },
            "owner" => checkpoint with { Owner = "other" },
            "sequence" => checkpoint with { Samples = [checkpoint.Samples[0], checkpoint.Samples[1] with { Sequence = 1 }] },
            "future" => checkpoint with { SavedTimestamp = 99 },
            _ => checkpoint
        };
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Info.FullName, "checkpoint.json");
        await checkpoint.SaveAsync(path);
        if (defect == "truncated") await File.WriteAllTextAsync(path, "{");
        if (defect == "overflow")
        {
            string json = await File.ReadAllTextAsync(path);
            await File.WriteAllTextAsync(path, json.Replace("\"ProcessorTimePct\":10",
                "\"ProcessorTimePct\":1e309", StringComparison.Ordinal));
        }

        var resumed = new SampleHistory(Period, Retention, clock);
        Func<Task> restore = async () => await HistoryCheckpoint.RestoreAsync(path, resumed, "test", boot, CancellationToken.None);
        if (defect is "truncated" or "overflow") await Assert.That(restore).Throws<JsonException>();
        else await Assert.That(restore).Throws<InvalidDataException>();
        await Assert.That(resumed.Read(Query).LastSequence).IsEqualTo(0L);
        await Assert.That(File.Exists(path)).IsTrue();
    }

    [Test]
    public async Task OnlyOwnerCanSaveAndConsumeAndReaderCloseLeavesOwnerRunning()
    {
        string name = $"KeepPC-tests-{Guid.NewGuid():N}";
        var owner = new MonitorSession(name);
        var reader = new MonitorSession(name);
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Info.FullName, "checkpoint.json");
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<long> run = owner.RunCollectorAsync(Period, Retention, null, stop.Token, Observe);
        string key;
        try
        {
            await Assert.That(owner.ArmHistoryForUpdate(path)).IsTrue();
            await Assert.That(reader.ArmHistoryForUpdate(path)).IsFalse();
            await Assert.That(() => reader.RunCollectorAsync(Period, Retention, null, stop.Token, Observe,
                restoreHistoryPath: path)).Throws<MonitorBusyException>();
            await using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await pipe.ConnectAsync(timeout.Token);
                await pipe.WriteAsync(new byte[1], timeout.Token);
            }
            HistoryReport report;
            do
            {
                report = await reader.ReadAsync(Query, timeout.Token);
            } while (report.Samples.Count == 0);
            key = report.SampleKey(report.Samples.Single());
            await Assert.That(run.IsCompleted).IsFalse();
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally
        {
            await stop.CancelAsync();
            await run;
        }

        await Assert.That(File.Exists(path)).IsTrue();
        var reports = new List<HistoryReport>();
        await owner.RunCollectorAsync(Period, Retention, 1, timeout.Token, Observe, reports.Add,
            restoreHistoryPath: path);
        await Assert.That(File.Exists(path)).IsFalse();
        var recovered = reports[0].Samples.Single();
        await Assert.That(reports[0].LatestProcesses).IsNull();
        await Assert.That(reports[0].SampleKey(recovered)).IsEqualTo(key);
        await Assert.That(reports[1].Samples.Single().StartsCollectorRun).IsTrue();
        await Assert.That(reports[1].LatestProcesses!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PreservesRejectedCheckpointAndAllowsNextSave()
    {
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        using var directory = new TempDirectory();
        using var stop = new CancellationTokenSource();
        string path = Path.Combine(directory.Info.FullName, "checkpoint.json");
        await File.WriteAllTextAsync(path, "{}");
        var errors = new List<Exception>();
        await host.RunCollectorAsync(Period, Retention, null, stop.Token, Observe, _ =>
        {
            if (!host.ArmHistoryForUpdate(path)) throw new InvalidOperationException();
            stop.Cancel();
        }, restoreHistoryPath: path, onHistoryError: errors.Add);

        await Assert.That(errors.Count).IsEqualTo(1);
        await Assert.That(errors[0] is JsonException).IsTrue();
        var rejected = directory.Info.GetFiles("*.rejected").Single();
        string contents = await File.ReadAllTextAsync(rejected.FullName);
        await Assert.That(contents).IsEqualTo("{}");
        await Assert.That(File.Exists(path)).IsTrue();
    }

    private static IEnumerable<LiveSample> Observe(TimeSpan period, CancellationToken token)
    {
        yield return Sample(DateTimeOffset.UtcNow, (int)period.TotalSeconds);
        token.WaitHandle.WaitOne();
    }

    private sealed class TempDirectory : IDisposable
    {
        internal DirectoryInfo Info { get; } = Directory.CreateTempSubdirectory("KeepPC-history-");
        public void Dispose() => Info.Delete(recursive: true);
    }
}
