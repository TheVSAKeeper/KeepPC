using System.Diagnostics;
using KeepPC.Core;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Tests;

public sealed class ProcessReadingsTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SourceUsesItsOwnTimestampAndDoesNotChangePause(bool preferOriginal)
    {
        var sampleTime = DateTimeOffset.Now.AddMinutes(-1);
        var currentTime = sampleTime.AddSeconds(1);
        var entry = Entry(7, sampleTime.AddMinutes(-2));
        var readings = new ProcessReadings(entry, sampleTime, preferOriginal);
        await Assert.That(readings.UseOriginal).IsEqualTo(preferOriginal);

        readings.Update(currentTime, [entry with { Threads = 12 }]);
        readings.SetShiftPause(true);
        readings.TogglePauseCommand.Execute(null);
        readings.SetShiftPause(false);
        readings.UseOriginal = true;
        await Assert.That(readings.SampleTime).IsEqualTo(sampleTime.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss"));
        await Assert.That(readings.OriginalCards.Single(c => c.Title == "Потоки").Value).IsEqualTo("1");
        readings.UseOriginal = false;
        readings.Update(currentTime.AddSeconds(1), [entry with { Threads = 15 }]);
        await Assert.That(readings.Paused).IsTrue();
        await Assert.That(readings.SampleTime).IsEqualTo(currentTime.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss"));
        await Assert.That(readings.Cards.Single(c => c.Title == "Потоки").Value).IsEqualTo("12");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IncompleteSampleAndDisconnectKeepSlotsAndAllowRecovery(bool samePidWithoutStart)
    {
        using var process = Process.GetCurrentProcess();
        var entry = Entry(process.Id, new DateTimeOffset(process.StartTime));
        var time = DateTimeOffset.Now;
        var readings = new ProcessReadings(entry, time);
        readings.Update(time, [entry]);
        readings.Update(time.AddSeconds(1), samePidWithoutStart ? [entry with { StartedAtUtc = null }] : []);

        await Assert.That(readings.CanUseCurrent).IsTrue();
        await Assert.That(readings.UseOriginal).IsFalse();
        await Assert.That(readings.Status).IsEqualTo("Процесс не найден в текущем замере");
        await Assert.That(readings.Cards.Select(c => c.Title).SequenceEqual(readings.OriginalCards.Select(c => c.Title))).IsTrue();
        await Assert.That(readings.Cards.All(c => c.Value == "–")).IsTrue();
        readings.Clear("Нет связи");
        await Assert.That(readings.Status).IsEqualTo("Нет связи");
        readings.Update(time.AddSeconds(2), [entry with { Threads = 12 }]);
        await Assert.That(readings.Cards.Single(c => c.Title == "Потоки").Value).IsEqualTo("12");
    }

    [Test]
    public async Task ReusedPidSelectsOriginalEvenWhilePaused()
    {
        var time = DateTimeOffset.Now;
        var entry = Entry(7, time.AddMinutes(-2));
        var readings = new ProcessReadings(entry, time);
        readings.Update(time, [entry]);
        readings.TogglePauseCommand.Execute(null);
        readings.Update(time.AddSeconds(2), [entry with { StartedAtUtc = time.AddSeconds(1), Threads = 12 }]);
        readings.UseOriginal = false;

        await Assert.That(readings.UseOriginal).IsTrue();
        await Assert.That(readings.CanUseCurrent).IsFalse();
        await Assert.That(readings.Paused).IsTrue();
        await Assert.That(readings.Status).IsEqualTo("Процесс завершился. Показан исходный замер.");
        await Assert.That(readings.OriginalCards.Single(c => c.Title == "Потоки").Value).IsEqualTo("1");
    }

    private static ProcessLiveEntry Entry(int pid, DateTimeOffset started) =>
        new(pid, 0, "Test", "", false, 1, 2, 3, null, 1, 0, 0, 0, 0) { StartedAtUtc = started };
}
