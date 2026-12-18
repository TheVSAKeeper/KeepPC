using KeepPC.Cli.Collectors;
using KeepPC.Cli.Formatting;
using KeepPC.Cli.Models;

namespace KeepPC.Tests;

public sealed class StartupTests
{
    [Test]
    [Arguments(0, false, false)]
    [Arguments(1, false, true)]
    [Arguments(-1, true, true)]
    public async Task TaskFailureDiffersFromEmptyResult(int code, bool timeout, bool failed)
    {
        var tasks = new List<StartupEntry>();
        var status = StartupCollector.ReadTasks(new(code, "", "", timeout), tasks);
        var report = new StartupReport(DateTimeOffset.UnixEpoch, [], [], tasks, []) { Sources = [status] };
        await Assert.That(status.Error != null).IsEqualTo(failed);
        if (timeout) await Assert.That(status.Error!).Contains("время");
        await Assert.That(ConsoleFormatter.FormatStartup(report)).Contains(failed ? "Tasks (incomplete)" : "Tasks (0)");
        await Assert.That(ConsoleFormatter.ToJson(report)).Contains("TaskScheduler");
    }

    [Test]
    public async Task PartialSourcesKeepReadableEntries()
    {
        var tasks = new List<StartupEntry>();
        var registry = new List<StartupEntry>();
        var key = StartupCollector.ReadSource(nameof(StartupReport.RegistryRun), "Run", () =>
        {
            registry.Add(new("Run", "Editor", "editor.exe", "Enabled"));
            throw new UnauthorizedAccessException();
        });
        var scheduler = StartupCollector.ReadTasks(new(1, "header\nhost,Task,1,Ready,3,4,5,6,task.exe", "", false), tasks);
        var report = new StartupReport(DateTimeOffset.UnixEpoch, registry, [], tasks, []) { Sources = [key, scheduler] };
        var text = ConsoleFormatter.FormatStartup(report);
        await Assert.That(text).Contains("Registry Run (1, incomplete)");
        await Assert.That(text).Contains("editor.exe");
        await Assert.That(text).Contains("Tasks (1, incomplete)");
        await Assert.That(text).Contains("task.exe");
    }
}
