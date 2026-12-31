using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class ArchiveTests
{
    internal static readonly DateTimeOffset Start = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    internal static LiveSample Sample(int second)
    {
        var sample = HistoryTests.Sample(second == 1 ? 98 : 1, 1234);
        var row = sample.Processes[0] with
        {
            Name = "Редактор",
            StartedAtUtc = Start.AddHours(second == 3 ? -1 : -2),
            SessionId = 42,
            Gpu = second == 0 ? null : new(second == 1 ? 0 : 10, "3D") { Adapters = new() { ["A"] = 10 } },
            HasCpuRate = second == 0 ? null : second != 1,
            Handles = second == 0 ? null : 0,
            WorkingSetMb = 100.1 + second / 3d,
            Traffic = second == 0 ? null : new(0, second * 3.14, NetworkRole.ManualRelay),
            DiskBytesPerSec = second / 1.01,
            ReadKbPerSec = second / 1024d / 1.02,
            TotalReadGb = second / 100d
        };
        return sample with
        {
            CapturedAtUtc = Start.AddSeconds(second),
            Elapsed = TimeSpan.FromSeconds(1.01),
            ProcessCounterSeconds = 1.02,
            Processes = [row, sample.Processes[0] with { Pid = 6, NetworkBitsPerSec = 127.5 }],
            Devices = new([new("adapter", 0, 123, LocalAddress: "private")], [])
        };
    }

    [Test]
    public async Task ArchiveRoundTripIncludesEveryProcessAndPreservesAvailability()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var archive = new HistoryArchive(path.FullName, new ArchiveClock(Start));
            var session = Guid.NewGuid();
            var history = new SampleHistory(TimeSpan.FromSeconds(1), null, TimeProvider.System);
            var samples = Enumerable.Range(0, 4).Select(Sample).ToArray();
            await using (var writer = archive.Start(session))
                foreach (var sample in samples) writer.Append(history.Append(sample));
            var minute = archive.List().Single();
            await Assert.That(minute.CpuPeak).IsEqualTo(98d);
            await Assert.That(minute.SessionId).IsEqualTo(session);
            var frames = archive.Read(minute);
            await Assert.That(frames.Length).IsEqualTo(4);
            for (int i = 0; i < frames.Length; i++)
            {
                var point = frames[i];
                var expected = samples[i].Processes[0] with { SessionId = 0 };
                var actual = point.Processes[0];
                await Assert.That(point.Sequence).IsEqualTo(i + 1L);
                await Assert.That(point.Devices.Network[0].LocalAddress).IsNull();
                await Assert.That(point.Processes.Length).IsEqualTo(2);
                await Assert.That(point.Processes[1]).IsEqualTo(samples[i].Processes[1]);
                await Assert.That(actual with { Gpu = null }).IsEqualTo(expected with { Gpu = null });
                await Assert.That(actual.Gpu?.Busy).IsEqualTo(expected.Gpu?.Busy);
                if (i >= 2) await Assert.That(actual.Gpu!.Adapters["A"]).IsEqualTo(10d);
            }
        }
        finally { path.Delete(true); }
    }

    [Test]
    public async Task ArchiveKeepsThirtyCalendarDaysAndRejectsAnExpiredKey()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var clock = new ArchiveClock(Start);
            var archive = new HistoryArchive(path.FullName, clock);
            var history = new SampleHistory(TimeSpan.FromSeconds(1), null, clock);
            await using (var first = archive.Start(Guid.NewGuid())) first.Append(history.Append(Sample(0)));
            var key = archive.List().Single().FirstKey;
            clock.Now = Start.AddDays(29);
            await Assert.That(archive.Find(key).Key).IsEqualTo(key);
            clock.Now = Start.AddDays(30);
            await using (var last = archive.Start(Guid.NewGuid()))
                last.Append(history.Append(Sample(0) with { CapturedAtUtc = clock.Now }));
            await Assert.That(archive.List().Length).IsEqualTo(1);
            await Assert.That(path.GetFiles("history-*.kpa").Length).IsEqualTo(1);
            await Assert.That(() => archive.Find(key)).Throws<InvalidOperationException>();
        }
        finally { path.Delete(true); }
    }

    [Test]
    public async Task TornIndexTailAndCorruptBlockDoNotReplaceAnExactSample()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var clock = new ArchiveClock(Start);
            var archive = new HistoryArchive(path.FullName, clock);
            var history = new SampleHistory(TimeSpan.FromSeconds(1), null, clock);
            await using (var first = archive.Start(Guid.NewGuid())) first.Append(history.Append(Sample(0)));
            var minute = archive.List().Single();
            await File.AppendAllBytesAsync(path.GetFiles("*.kpi").Single().FullName, new byte[7]);
            await using (var second = archive.Start(Guid.NewGuid())) second.Append(history.Append(Sample(1)));
            await Assert.That(archive.List().Length).IsEqualTo(2);
            using (var file = path.GetFiles("*.kpa").Single().OpenWrite())
            {
                file.Position = minute.Offset;
                await file.WriteAsync(new byte[4]);
            }
            await Assert.That(() => archive.Find(minute.FirstKey)).Throws<InvalidDataException>();
            await Assert.That(archive.Find(archive.List()[1].FirstKey).Cpu.ProcessorTimePct).IsEqualTo(98d);
        }
        finally { path.Delete(true); }
    }

    [Test]
    public async Task CollectorFlushesTheLastMinuteAndCanDisableRecording()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var archive = new HistoryArchive(path.FullName, new ArchiveClock(Start));
            var session = new MonitorSession(Guid.NewGuid().ToString("N"), (_, _) => [Sample(1), Sample(61), Sample(2), Sample(122)]) { Archive = archive };
            foreach (var record in new[] { true, false })
            {
                session.RecordArchive = record;
                await session.RunAsync(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 4, CancellationToken.None);
                var minutes = archive.List();
                await Assert.That(minutes.Length).IsEqualTo(4);
                await Assert.That(archive.Find(minutes[1].LastKey).Sequence).IsEqualTo(2L);
            }
        }
        finally { path.Delete(true); }
    }

    [Test]
    public async Task ArchiveHandlesReorderingExitsAndIdenticalRows()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var archive = new HistoryArchive(path.FullName, new ArchiveClock(Start));
            var history = new SampleHistory(TimeSpan.FromSeconds(1), null, TimeProvider.System);
            var first = Sample(0);
            var one = first.Processes[0] with { SessionId = 0 };
            var two = first.Processes[1];
            ProcessLiveEntry[][] rows = [[one, two], [one, two], [two, one], [two], [], [one]];
            await using (var writer = archive.Start(history.SessionId))
                foreach (var entries in rows) writer.Append(history.Append(first with { Processes = entries }));
            var data = archive.Read(archive.List().Single());
            for (int i = 0; i < rows.Length; i++)
                await Assert.That(data[i].Processes.SequenceEqual(rows[i])).IsTrue();
        }
        finally { path.Delete(true); }
    }

    internal sealed class ArchiveClock(DateTimeOffset now) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
