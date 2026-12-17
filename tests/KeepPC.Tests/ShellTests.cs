using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;
using KeepShell.Testing;
using KeepShell.Testing.Rules;

namespace KeepPC.Tests;

public sealed class ShellTests
{
    private sealed class ClipboardDouble : IClipboardService
    {
        public string? Text { get; set; }
        public bool TrySetText(string? text) => (Text = text) != null;
    }

    private static HistoryReport Report(Guid session, params int[] numbers)
    {
        var period = TimeSpan.FromSeconds(1);
        var points = numbers.Select(n => new HistoryPoint(n, DateTimeOffset.UnixEpoch.AddSeconds(n), period,
            new(n, null, null, 8), new(32, 12, 20, 40, 12, null, null), [], 1, [], [], [], [])).ToArray();
        return new(1, session, numbers[^1], period, TimeSpan.FromMinutes(15),
            points[0].CapturedAtUtc, points[^1].CapturedAtUtc, points);
    }

    [Test]
    public async Task PausedSampleRetainsIdentityUntilItExpires()
    {
        var clipboard = new ClipboardDouble();
        var dashboard = new DashboardViewModel(clipboard, new());
        var report = Report(Guid.NewGuid(), 1, 2);
        dashboard.Display(report);
        dashboard.Seek(0);
        dashboard.Display(Report(report.SessionId, 1, 2, 3));
        dashboard.CopyCommand.Execute(null);
        await Assert.That(clipboard.Text).IsEqualTo(new AgentCommand().ForSample(report.SampleKey(1)));
        clipboard.Text = null;
        dashboard.Display(Report(report.SessionId, 2, 3, 4));
        dashboard.CopyCommand.Execute(null);
        await Assert.That(clipboard.Text).IsNull();
        dashboard.TogglePauseCommand.Execute(null);
        await Assert.That(dashboard.Current).IsEqualTo("4 %");
        await Assert.That(dashboard.Chart!.Values.Count).IsEqualTo(3);
    }

    [Test]
    public async Task NewCollectorDiscardsOldSelectionAndError()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        dashboard.Display(Report(Guid.NewGuid(), 9, 10));
        dashboard.Seek(0);
        dashboard.ShowError("Нет связи");
        await Assert.That(dashboard.CanCopy).IsFalse();
        dashboard.Display(Report(Guid.NewGuid(), 1));
        await Assert.That(dashboard.Paused).IsFalse();
        await Assert.That(dashboard.CanCopy).IsTrue();
        await Assert.That(dashboard.Current).IsEqualTo("1 %");
    }

    [Test]
    public async Task ShellCompositionAndViewsAreValid()
    {
        PackScheme.Ensure();
        using var services = App.ConfigureServices(new MemorySettings());
        var missing = ViewPairRule.MissingViews(typeof(App).Assembly,
            type => type == typeof(DashboardViewModel) || type == typeof(PreferencesViewModel));
        await Assert.That(missing.Count).IsEqualTo(0).Because(RuleViolation.Report(missing));
    }

    [Test]
    public async Task MarkupAndPlatformAccessFollowShellRules()
    {
        var root = Path.GetFullPath("../../../../../src/KeepPC.Wpf", AppContext.BaseDirectory);
        var violations = PlatformCallRule.Check(ProjectFiles.Enumerate(Path.Combine(root, "ViewModels"), "*.cs"), root)
            .Concat(ProjectFiles.Enumerate(root, "*.xaml").SelectMany(file =>
                MarkupRules.PackUris(file, root).Concat(MarkupRules.ReadOnlyBindings(file, root)))).ToArray();
        await Assert.That(violations.Length).IsEqualTo(0).Because(RuleViolation.Report(violations));
    }
}
