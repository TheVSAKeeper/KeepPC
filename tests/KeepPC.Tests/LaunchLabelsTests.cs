using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Tests.HistoryTests;

namespace KeepPC.Tests;

public sealed class LaunchLabelsTests
{
    private static readonly ProcessLiveEntry Host = Sample(2, 70).Processes[0] with
    {
        Name = "dotnet",
        StartedAtUtc = DateTimeOffset.UnixEpoch,
        ParentPid = 27,
        ParentName = "PowerShell",
        ParentAlive = true
    };
    private const string Command = @"dotnet build C:\private\Workspace.csproj --password=secret";

    private static HistoryReport Report(Guid session, int sequence, params ProcessLiveEntry[] rows) =>
        ShellTests.Report(session, sequence) with { LatestProcesses = rows, OldestAvailableSequence = 1 };

    [Test]
    public async Task OptInReadsOnlyKnownHostsOncePerLaunchAndExpiresWithHistory()
    {
        var session = Guid.NewGuid();
        int reads = 0;
        var labels = new LaunchLabels(row =>
        {
            Interlocked.Increment(ref reads);
            return LaunchPurpose.Read(row.Name, Command);
        });
        var report = Report(session, 1, Host, Host with { Pid = 71, Name = "Editor" }, Host with { Pid = 72, StartedAtUtc = null });
        await labels.ObserveAsync(report);
        await Assert.That(reads).IsEqualTo(0);
        labels.Enable(true);
        await labels.ObserveAsync(report);
        await labels.ObserveAsync(Report(session, 2, Host));
        await Assert.That(reads).IsEqualTo(1);
        await Assert.That(labels.For(Host)).IsEqualTo("Workspace · Сборка");
        var replacement = Host with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddTicks(1) };
        await Assert.That(labels.For(replacement)).IsNull();
        await labels.ObserveAsync(Report(session, 3, replacement));
        await Assert.That(reads).IsEqualTo(2);
        await Assert.That(labels.For(Host, session)).IsNotNull();
        await Assert.That(labels.For(Host, Guid.NewGuid())).IsNull();
        await labels.ObserveAsync(Report(session, 4) with { OldestAvailableSequence = 3 });
        await Assert.That(labels.For(Host)).IsNull();
        await Assert.That(labels.For(replacement)).IsNotNull();
        await labels.ObserveAsync(Report(Guid.NewGuid(), 1));
        await Assert.That(labels.For(replacement)).IsNull();
    }

    [Test]
    public async Task TheSameLabelAppearsInLiveAndHistoricalSearchButNotInExports()
    {
        var history = new SampleHistory(TimeSpan.FromSeconds(1), null, new Clock());
        history.Append(Sample(2, Host.Pid) with { Processes = [Host] });
        var report = history.Read(new HistoryQuery(0, 3, 0), latestOnly: true);
        var page = new ProcessesViewModel { Labels = new(row => LaunchPurpose.Read(row.Name, Command)) };
        page.Labels.Enable(true);
        await page.Labels.ObserveAsync(report);
        page.Display([Host], report.Samples.Single(), new HashSet<int>());
        page.Search = "Workspace";
        var row = page.Rows.Single(item => item.Pid == "70");
        await Assert.That(row.Origin).IsEqualTo("Workspace · Сборка · От PowerShell");
        await Assert.That(row.Hint).DoesNotContain("private");
        var view = new ProcessHistoryViewModel((query, token) => Task.FromResult(history.ReadProcesses(query, token)!),
            caption: page.Labels.For);
        await view.OpenAsync();
        view.Search = "workspace";
        await Assert.That(view.Rows.Single().Detail).Contains("Workspace · Сборка");
        var snapshot = history.ReadProcesses(new ProcessQuery(ProcessMetric.Cpu).At(report.SampleKey(1)), CancellationToken.None);
        string json = ConsoleFormatter.ToJson(report) + ConsoleFormatter.ToJson(snapshot);
        foreach (string forbidden in new[] { "Workspace", "secret", "private\\", "csproj", "password" })
            await Assert.That(json).DoesNotContain(forbidden);

        page.Labels.Enable(false);
        page.UpdateOrigins();
        await Assert.That(page.Rows.Count).IsEqualTo(0);
        page.Search = "";
        await Assert.That(page.Rows.Single(item => item.Pid == "70").Origin).IsEqualTo("От PowerShell");
    }

    [Test]
    public async Task DisablingRecognitionDiscardsAnOutstandingRead()
    {
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var labels = new LaunchLabels(row =>
        {
            began.SetResult();
            release.Wait();
            return LaunchPurpose.Read(row.Name, Command);
        });
        labels.Enable(true);
        var reading = labels.ObserveAsync(Report(Guid.NewGuid(), 1, Host));
        try
        {
            await began.Task;
            labels.Enable(false);
            labels.Enable(true);
        }
        finally { release.Set(); }
        await reading;
        await Assert.That(labels.For(Host)).IsNull();
    }
}
