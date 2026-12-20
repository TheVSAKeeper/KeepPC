using KeepPC.Cli;
using KeepPC.Cli.Formatting;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Tests.HistoryTests;

namespace KeepPC.Tests;

public sealed class WholeSessionTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task MorningProcessIsOnlyKeptForWholeSession(bool whole)
    {
        var clock = new Clock();
        var history = new SampleHistory(TimeSpan.FromSeconds(1), whole ? null : TimeSpan.FromHours(1), clock);
        var morning = Sample(2, 45);
        history.Append(morning);
        var first = history.Read(new(0, 3, 0));
        var key = first.SampleKey(1);
        clock.Seconds = 9 * 3600;
        history.Append(Sample(4, 95) with { CapturedAtUtc = morning.CapturedAtUtc.AddHours(9) });
        var report = history.Read(new(0, 3, 0));
        await Assert.That(report.WholeSession).IsEqualTo(whole);
        await Assert.That(report.Contains(first.Samples[0])).IsEqualTo(whole);
        await Assert.That(history.Read(new(60, 3, 0)).Samples.Single().Sequence).IsEqualTo(2L);
        if (whole)
        {
            await Assert.That(report.SelectSample(key).Samples[0].TopMemory.Single().Pid).IsEqualTo(45);
            await Assert.That(ConsoleFormatter.ToJson(report)).Contains("WholeSession");
        }
        else await Assert.That(() => report.SelectSample(key)).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task SessionRangeReachesFirstPointAndReturnsToLiveMinute()
    {
        var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new AgentCommand());
        var report = ShellTests.Report(Guid.NewGuid(), 1, 32000) with { Retention = TimeSpan.Zero };
        dashboard.Display(report);
        await Assert.That(dashboard.LastIndex).IsEqualTo(0);
        for (int i = 0; i < 5; i++) dashboard.ToggleRangeCommand.Execute(null);
        await Assert.That(dashboard.RangeLabel).IsEqualTo("Весь сеанс");
        await Assert.That(dashboard.LastIndex).IsEqualTo(1);
        dashboard.Seek(0);
        await Assert.That(dashboard.CanCopy).IsTrue();
        dashboard.ToggleRangeCommand.Execute(null);
        await Assert.That(dashboard.LastIndex).IsEqualTo(0);
        await Assert.That(dashboard.RangeLabel).IsEqualTo("60 с");
    }

    [Test]
    [Arguments("--whole-session --minutes 5")]
    [Arguments("--minutes 5 --whole-session")]
    public async Task CollectorRejectsAmbiguousRetention(string options)
    {
        await Assert.That(() => MonitorCommand.RunAsync(("monitor " + options).Split(' '))).Throws<ArgumentException>();
    }
}
