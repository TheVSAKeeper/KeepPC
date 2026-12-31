using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class UsageTests
{
    private static readonly DateTimeOffset Start = new(new DateTime(2024, 12, 15, 12, 0, 0, DateTimeKind.Local));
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
            var view = new Wpf.ViewModels.UsageViewModel(async (period, token, _) => await client.ReadUsageAsync(period, token));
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
    public async Task DailySnapshotsReplaceWithoutDuplicatingOrPersistingDetails()
    {
        var folder = Directory.CreateTempSubdirectory("KeepPC-usage-");
        try
        {
            var history = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(1), null, (_, _) => "identity");
            var row = Run(17) with { Name = @"C:\Private\Editor.exe" };
            history.Append([row], Start, 1, At(0, 17));
            history.Append([row], Start.AddSeconds(1), 2, At(1, 17));
            using (var store = new UsageStore(folder.FullName))
            {
                store.Open();
                store.Write(Today, history.Days[Today]);
                store.Write(Today, history.Days[Today]);
            }
            var json = await File.ReadAllTextAsync(folder.GetFiles("*.json").Single().FullName);
            foreach (string forbidden in new[] { "Private", "Pid", "Sequence", "Started", "Intervals", "Window", "Command" })
                await Assert.That(json.Contains(forbidden, StringComparison.OrdinalIgnoreCase)).IsFalse();
            var restored = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(1), null, (_, _) => null);
            using var reader = new UsageStore(folder.FullName);
            reader.Open();
            reader.Restore(restored.Days);
            var app = restored.Read(UsagePeriod.Today, Today).Rows.Single();
            await Assert.That(app.Total).IsEqualTo(TimeSpan.FromSeconds(1));
            await Assert.That(app.Foreground).IsEqualTo(app.Total);
            await Assert.That(app.Intervals).IsEmpty();
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task ClearThroughSecondReaderPersistsAcrossRestartAndKeepsSamples()
    {
        var folder = Directory.CreateTempSubdirectory("KeepPC-usage-");
        try
        {
            var day = new UsageDay { From = Start, Until = Start.AddSeconds(10), Observed = 10000 };
            day.Add("key", "Editor", 10000, UsageState.Unknown, 1);
            using (var store = new UsageStore(folder.FullName))
            {
                store.Open();
                store.Write(Today, day);
            }
            var name = $"KeepPC-tests-{Guid.NewGuid():N}";
            var host = new MonitorSession(name) { UsageDirectory = folder.FullName };
            using var stop = new CancellationTokenSource();
            var run = host.RunAsync(TimeSpan.FromMinutes(1), null, null, stop.Token);
            try
            {
                var other = new MonitorSession(name);
                var before = await other.ReadUsageAsync(UsagePeriod.All, stop.Token);
                await Assert.That(before.Rows.Single().Total).IsEqualTo(TimeSpan.FromSeconds(10));
                var cleared = await other.ClearUsageAsync(UsagePeriod.All, stop.Token);
                await Assert.That(cleared.Warning).IsNull();
                await Assert.That(cleared.Rows).IsEmpty();
                await Assert.That((await host.ReadAsync(new(0, 1, 0), stop.Token)).SessionId).IsEqualTo(before.SessionId);
            }
            finally
            {
                await stop.CancelAsync();
                await run;
            }
            await using var reloaded = new UsageCollector(Guid.NewGuid(), TimeSpan.FromSeconds(1), null, folder.FullName);
            await Assert.That(reloaded.Read(UsagePeriod.All).Rows).IsEmpty();
            await Assert.That(folder.GetFiles("*.json")).IsEmpty();
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task DamagedDayCannotBeSilentlyOverwritten()
    {
        var folder = Directory.CreateTempSubdirectory("KeepPC-usage-");
        try
        {
            var file = Path.Combine(folder.FullName, "usage-2026-12-15.json");
            await File.WriteAllTextAsync(file, "{}");
            await using var collector = new UsageCollector(Guid.NewGuid(), TimeSpan.FromSeconds(1), null, folder.FullName);
            await Assert.That(collector.Read(UsagePeriod.All).Warning).IsNotNull();
            await collector.FlushAsync();
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("{}");
            await collector.ClearAsync();
            await Assert.That(collector.Read(UsagePeriod.All).Warning).IsNull();
            await Assert.That(File.Exists(file)).IsFalse();
        }
        finally { folder.Delete(true); }
    }

    [Test]
    [Arguments(UsagePeriod.Today, 1)]
    [Arguments(UsagePeriod.Yesterday, 1)]
    [Arguments(UsagePeriod.Week, 7)]
    [Arguments(UsagePeriod.Month, 30)]
    [Arguments(UsagePeriod.All, 35)]
    public async Task CalendarWindowsDoNotDependOnRetention(UsagePeriod period, int days)
    {
        var usage = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5), (_, _) => "test");
        for (int i = 0; i < 35; i++)
        {
            var day = new UsageDay { From = Start.AddDays(-i), Until = Start.AddDays(-i).AddSeconds(2), Observed = 2000 };
            day.Add("key", "Test", 2000, UsageState.Unknown, 1);
            usage.Days.Add(Today.AddDays(-i), day);
        }
        var report = usage.Read(period, Today);
        await Assert.That(report.Rows.Single().Launches).IsEqualTo(days);
        await Assert.That(report.Observed).IsEqualTo(TimeSpan.FromSeconds(2 * days));
        await Assert.That(report.Until).IsEqualTo(Start.AddDays(period == UsagePeriod.Yesterday ? -1 : 0).AddSeconds(2));
        await Assert.That(report.Rows.Single().Intervals).IsEmpty();
    }

    [Test]
    public async Task ClockChangeAndLostFocusRemainUnknown()
    {
        var usage = new UsageHistory(Guid.NewGuid(), 1, TimeSpan.FromSeconds(1), null, (_, _) => "shared");
        var app = Run(10) with { Name = "dotnet" };
        usage.Append([app], Start, 1, At(0, 10));
        usage.Append([app], Start.AddSeconds(1), 2, At(1, 0));
        usage.Append([app], Start.AddHours(-1), 3, At(2, 10));
        usage.Append([app], Start.AddHours(-1).AddSeconds(1), 4, At(3, 10, new FocusChange(1100, 10)));
        var report = usage.Read(UsagePeriod.Today, Today);
        await Assert.That(report.Rows.Single().Name).Contains("общий хост");
        await Assert.That(report.HasGaps).IsTrue();
        await Assert.That(report.Observed).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(report.KnownFocus).IsEqualTo(TimeSpan.Zero);
        await Assert.That(report.Rows.Single().Background).IsEqualTo(TimeSpan.Zero);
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
