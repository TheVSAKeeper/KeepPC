using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class UsageTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 15)));
    private static readonly DateOnly Today = DateOnly.FromDateTime(Start.LocalDateTime);
    private static ProcessLiveEntry Run(int pid, int start = -1) =>
        HistoryTests.Sample(0, pid).Processes[0] with { SessionId = 1, StartedAtUtc = Start.AddSeconds(start) };
    private static FocusReading At(int seconds, int pid, params FocusChange[] events) =>
        new(seconds * 1000L, TimeSpan.FromSeconds(seconds).Ticks, pid, events);

    [Test]
    public async Task SimultaneousProcessesDoNotMultiplyPresenceOrAssumeBackground()
    {
        var usage = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromMinutes(5), null, (pid, _) => pid == 99 ? "editor" : "browser");
        var rows = Enumerable.Range(10, 10).Append(99).Select(pid => Run(pid)).ToArray();
        for (int i = 0; i <= 12; i++)
        {
            int pid = i < 4 ? 10 : i == 4 ? 0 : 99;
            FocusChange[] changes = i == 4 ? [new(1200000, 0)] : i == 5 ? [new(1500000, 99)] : [];
            usage.Append(rows, Start.AddMinutes(i * 5), i + 1, At(i * 300, pid, changes));
        }
        var report = usage.Read(UsagePeriod.Today, Today);
        var browser = report.Rows.Single(r => r.Identity == "browser");
        await Assert.That(browser.Total).IsEqualTo(TimeSpan.FromHours(1));
        await Assert.That(browser.Foreground).IsEqualTo(TimeSpan.FromMinutes(20));
        await Assert.That(browser.Unknown).IsEqualTo(TimeSpan.FromMinutes(5));
        await Assert.That(browser.Background).IsEqualTo(TimeSpan.FromMinutes(35));
        await Assert.That(browser.Intervals.Length).IsEqualTo(3);
        await Assert.That(report.KnownFocus).IsEqualTo(TimeSpan.FromMinutes(55));
    }

    [Test]
    public async Task SwitchesBetweenSamplesAndIdenticalNames()
    {
        var usage = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(1), null, (pid, _) => pid.ToString());
        ProcessLiveEntry[] rows = [Run(10), Run(11), Run(12) with { SessionId = 2 }];
        usage.Append(rows, Start, 1, At(0, 10));
        usage.Append(rows, Start.AddSeconds(1), 2, At(1, 10, new(150, 11), new(850, 10)));
        var report = usage.Read(UsagePeriod.Today, Today);
        await Assert.That(report.Rows.Length).IsEqualTo(2);
        await Assert.That(report.Rows.Single(r => r.Identity == "11").Foreground).IsEqualTo(TimeSpan.FromMilliseconds(700));
        await Assert.That(report.Rows.Single(r => r.Identity == "10").Background).IsEqualTo(TimeSpan.FromMilliseconds(700));
    }

    [Test]
    public async Task ReusedPidGapsAndNewLaunches()
    {
        var usage = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(2), null, (_, _) => "app");
        usage.Append([Run(10)], Start, 1, At(0, 10));
        usage.Append([Run(10)], Start.AddSeconds(2), 2, At(2, 10));
        usage.Append([], Start.AddSeconds(4), 3, At(4, 0));
        usage.Append([Run(10, 5)], Start.AddSeconds(6), 4, At(6, 10));
        usage.Append([Run(10, 5)], Start.AddSeconds(16), 5, At(16, 10));
        usage.Append([Run(10, 17)], Start.AddSeconds(18), 6, At(18, 10));
        var app = usage.Read(UsagePeriod.All, Today).Rows.Single();
        await Assert.That(app.Total).IsEqualTo(TimeSpan.FromSeconds(4));
        await Assert.That(app.Launches).IsEqualTo(2);
        await Assert.That(app.Unknown).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(app.Intervals.Any(i => i.State == UsageState.Gap)).IsTrue();
        await Assert.That(app.Intervals.Any(i => i.State == UsageState.Closed)).IsTrue();
    }

    [Test]
    public async Task MidnightSleepLockAndRetention()
    {
        var usage = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), (_, _) => null);
        var before = Start.AddHours(12).AddSeconds(-1);
        usage.Append([Run(10)], before, 1, At(0, 0));
        usage.Append([Run(10)], before.AddSeconds(2), 2, At(2, 0));
        usage.Append([Run(10)], before.AddSeconds(4), 3, At(4, 0) with { AwakeTicks = TimeSpan.FromSeconds(2).Ticks });
        var yesterday = usage.Read(UsagePeriod.Yesterday, Today.AddDays(1));
        var today = usage.Read(UsagePeriod.Today, Today.AddDays(1));
        await Assert.That(yesterday.Observed).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(today.Rows.Single().Unknown).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(today.KnownFocus).IsEqualTo(TimeSpan.Zero);
        await Assert.That(today.Rows.Single().Name).Contains("по имени");
        await Assert.That(yesterday.Rows.Single().Intervals.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UsageReadersShareOneCollectorAndCliUnits()
    {
        string name = $"KeepPC-tests-{Guid.NewGuid():N}";
        var host = new MonitorSession(name);
        using var stop = new CancellationTokenSource();
        var run = host.RunAsync(TimeSpan.FromMinutes(1), null, null, stop.Token);
        try
        {
            var client = new MonitorSession(name);
            var view = new Wpf.ViewModels.UsageViewModel(async (period, token) => await client.ReadUsageAsync(period, token));
            await view.EnsureAsync();
            var other = await host.ReadUsageAsync(UsagePeriod.Today, stop.Token);
            await Assert.That(view.SessionId).IsEqualTo(other.SessionId);
            await Assert.That(view.SessionId).IsNotEqualTo(Guid.Empty);
            await Assert.That(Cli.Formatting.ConsoleFormatter.ToJson(other)).Contains("Today");
        }
        finally
        {
            await stop.CancelAsync();
            await run;
        }
    }

    [Test]
    public async Task OlderCollectorRejectsUsageWithoutAffectingHistory()
    {
        var host = new MonitorSession($"KeepPC-tests-{Guid.NewGuid():N}");
        var history = new SampleHistory(TimeSpan.FromSeconds(1), null, TimeProvider.System);
        using var stop = new CancellationTokenSource();
        var run = host.ServeAsync(history, stop.Token);
        try
        {
            await Assert.That(() => host.ReadUsageAsync(UsagePeriod.Today, stop.Token)).Throws<InvalidOperationException>();
            await Assert.That((await host.ReadAsync(new(0, 1, 0), stop.Token)).SessionId).IsEqualTo(history.SessionId);
        }
        finally
        {
            await stop.CancelAsync();
            try { await run; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [Test]
    public async Task NativeSessionAndInstanceMatchCurrentProcess()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        byte[]? buffer = null;
        var processes = WindowsSampler.CaptureProcessSnapshot(ref buffer);
        await Assert.That(processes[process.Id].SessionId).IsEqualTo(process.SessionId);
        await Assert.That(ForegroundMonitor.ApplicationKey(process.Id, new DateTimeOffset(process.StartTime))).IsNotNull();
        await Assert.That(ForegroundMonitor.ApplicationKey(process.Id, new DateTimeOffset(process.StartTime).AddSeconds(-1))).IsNull();
    }
}
