using System.IO;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using KeepShell.Testing;
using KeepShell.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace KeepPC.Tests;

public sealed class UpdateHistoryFeedTests
{
    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task OwnerCloseGatesUpdateAndNextFeedRestoresHistory(bool prepared, bool failSave)
    {
        PackScheme.Ensure();
        var directory = Directory.CreateTempSubdirectory("KeepPC-feed-history-");
        try
        {
            string name = $"KeepPC-tests-{Guid.NewGuid():N}";
            string path = Path.Combine(directory.FullName, "history.json");
            using var settings = new SettingsStore(Path.Combine(directory.FullName, "monitor.toml"));
            using var themes = new ThemeSelectionViewModel(settings);
            var preferences = new PreferencesViewModel(settings, themes);
            var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
            var first = new TaskCompletionSource<HistoryReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            var feed = new MonitorFeed(new MonitorSession(name, Observe), new(), preferences, new FeedDispatcher(() =>
            {
                if (dashboard.Report is { Samples.Count: > 0 } report) first.TrySetResult(report);
            }), NullLogger<MonitorFeed>.Instance, path);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var watch = feed.WatchAsync(dashboard, stop.Token);
            HistoryReport before;
            try
            {
                before = await first.Task.WaitAsync(timeout.Token);
                if (failSave) await File.WriteAllTextAsync(path, "existing checkpoint", timeout.Token);
                if (prepared) feed.ArmUpdateShutdown();
                await Assert.That(feed.CanApplyUpdate).IsFalse();
            }
            finally
            {
                await stop.CancelAsync();
                await watch;
            }

            if (prepared) feed.CompleteUpdateShutdown(preparedIsCurrent: true);
            await Assert.That(feed.CanApplyUpdate).IsEqualTo(prepared && !failSave);
            await Assert.That(File.Exists(path)).IsEqualTo(prepared);
            if (failSave)
            {
                await Assert.That(await File.ReadAllTextAsync(path, timeout.Token)).IsEqualTo("existing checkpoint");
                await Assert.That(directory.GetFiles("*.tmp").Length).IsEqualTo(0);
            }
            if (!feed.CanApplyUpdate) return;

            var restoredDashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
            var reports = new List<HistoryReport>();
            using var restartStop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var restarted = new MonitorFeed(new MonitorSession(name, Observe), new(), preferences, new FeedDispatcher(() =>
            {
                if (restoredDashboard.Report is not { Samples.Count: > 0 } report) return;
                reports.Add(report);
                if (reports.Count == 2) live.TrySetResult();
            }), NullLogger<MonitorFeed>.Instance, path);
            var restartedWatch = restarted.WatchAsync(restoredDashboard, restartStop.Token);
            try { await live.Task.WaitAsync(timeout.Token); }
            finally
            {
                await restartStop.CancelAsync();
                await restartedWatch;
            }

            var restored = reports[0].Samples.Single();
            await Assert.That(restored.IsRestored).IsTrue();
            await Assert.That(reports[0].LatestProcesses).IsNull();
            await Assert.That(reports[0].SampleKey(restored)).IsEqualTo(before.SampleKey(before.Samples.Single()));
            await Assert.That(reports[1].Samples.Single().StartsCollectorRun).IsTrue();
            await Assert.That(reports[1].LatestProcesses!.Count).IsEqualTo(1);
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally { directory.Delete(recursive: true); }
    }

    private static IEnumerable<LiveSample> Observe(TimeSpan period, CancellationToken token)
    {
        yield return new(DateTimeOffset.UtcNow, period, new(10, null, null, 8),
            new(32, 12, 20, 40, 12, null, null), [],
            [new(10, 0, "test-process", "", false, 1, 1, 1, null, 1, 0, 0, 0, 0)], null, null);
        token.WaitHandle.WaitOne();
    }

    private sealed class FeedDispatcher(Action afterInvoke) : IUiDispatcher
    {
        public bool HasAccess => true;
        public void Invoke(Action action)
        {
            action();
            afterInvoke();
        }

        public IUiTimer CreateTimer(TimeSpan interval, Action tick) => throw new NotSupportedException();
    }
}
