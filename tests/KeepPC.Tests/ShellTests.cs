using System.Reflection;
using System.Windows;
using System.Windows.Media;
using KeepPC.Wpf.Themes;
using KeepShell.Bootstrap;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;
using KeepShell.Testing;
using KeepShell.ViewModels;
using KeepShell.Diagnostics;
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
    public async Task ResourceListUsesHardwareAndLinkStateNotActivity()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var report = Report(Guid.NewGuid(), 1);
        var point = report.Samples[0] with
        {
            Devices = new([new("LAN", 0, 0, true), new("Offline", 0, 0, false), new("Unknown", 0, 0)],
                [new("sw", 10, 1, "Software", null, false), new("gpu", 0, 0, "Card", 37, true)]),
            PhysicalDisks = [new("0 D:", 0, 0, 0, 0, "SSD", "NVMe")]
        };
        dashboard.Display(report with { Samples = [point] });
        await Assert.That(dashboard.Rows.Count).IsEqualTo(6);
        await Assert.That(dashboard.Rows.Single(r => r.Subtitle == "Card").Value).Contains("37 °C");
        await Assert.That(dashboard.Rows.Any(r => r.Subtitle == "SSD (NVMe)")).IsTrue();
        await Assert.That(dashboard.Rows.Any(r => r.Title == "LAN")).IsTrue();
        await Assert.That(dashboard.Rows.Any(r => r.Title == "Unknown")).IsTrue();
    }

    [Test]
    public async Task ProcessorHistoryKeepsGapsAndSwitchesToTotalWithoutLosingCursor()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var report = Report(Guid.NewGuid(), 1, 2);
        var points = report.Samples.Select(p => p with
        {
            Cpu = p.Cpu with { Processors = p.Sequence == 1 ? [new(0, 1, 22)] : [new(0, 0, 42), new(0, 1, 31)] }
        }).ToArray();
        dashboard.Display(report with { Samples = points });
        dashboard.Seek(0);
        await Assert.That(dashboard.Chart!.Processors[0].Values[0]).IsNull();
        await Assert.That(dashboard.Chart.Processors[1].Values[0]).IsEqualTo(22d);
        dashboard.ToggleProcessorsCommand.Execute(null);
        await Assert.That(dashboard.Chart.Processors.Count).IsEqualTo(0);
        await Assert.That(dashboard.Chart.Cursor).IsEqualTo(0);
        await Assert.That(dashboard.Paused).IsTrue();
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
            type => type == typeof(DashboardViewModel) || type == typeof(PreferencesViewModel) ||
                type == typeof(ProcessesViewModel) || type == typeof(AboutViewModel) || type == typeof(DeferredPage));
        await Assert.That(missing.Count).IsEqualTo(0).Because(RuleViolation.Report(missing));
    }

    [Test]
    public async Task ResetOnlyChangesSelectedSettingsAndSurvivesReopening()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using var themes = new ThemeSelectionViewModel(store);
        var settings = new PreferencesViewModel(store, themes)
        {
            PeriodSeconds = 5,
            RetentionMinutes = 30,
            Pinned = true,
            MiniCharts = false
        };
        settings.Sections.Restore("sampling");
        var reopened = new PreferencesViewModel(store, themes);
        await Assert.That(reopened.PeriodSeconds).IsEqualTo(5);
        await Assert.That(reopened.RetentionMinutes).IsEqualTo(30);
        await Assert.That(reopened.Sections.SelectedPath).IsEqualTo("sampling");
        reopened.ResetSectionCommand.Execute("sampling");
        var reset = new PreferencesViewModel(store, themes);
        await Assert.That(reset.PeriodSeconds).IsEqualTo(1);
        await Assert.That(reset.RetentionMinutes).IsEqualTo(15);
        await Assert.That(reset.Pinned).IsTrue();
        await Assert.That(reset.MiniCharts).IsFalse();
        foreach (var section in reset.Sections.Items)
            reset.ResetSectionCommand.Execute(section.Key);
        await Assert.That(reset.Pinned).IsFalse();
        await Assert.That(reset.MiniCharts).IsTrue();
    }

    [Test]
    public async Task CollectorCardTracksLiveDataWhileDashboardIsHidden()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var card = new CollectorCard(dashboard);
        await Assert.That(card.State).IsEqualTo(DiagnosticsCardState.Unknown);
        dashboard.SetHidden(true);
        dashboard.Display(Report(Guid.NewGuid(), 7));
        await Assert.That(card.State).IsEqualTo(DiagnosticsCardState.Ok);
        await Assert.That(card.Rows.Last().Value).IsEqualTo("7");
        dashboard.ShowError("Нет связи");
        await Assert.That(card.State).IsEqualTo(DiagnosticsCardState.Error);
    }

    [Test]
    public async Task KeepPcThemeCoversShellPaletteAndOriginalSeries()
    {
        PackScheme.Ensure();
        var modules = typeof(App).Assembly.GetCustomAttributes<ThemeModuleAttribute>();
        await Assert.That(modules.Any(m => m.ModuleType == typeof(KeepPcTheme))).IsTrue();
        var result = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var definition = new KeepPcTheme().Definition;
                var baseline = new ResourceDictionary { Source = ThemeManager.DefaultDark.Palette };
                var palette = new ResourceDictionary { Source = definition.Palette };
                var expected = new Dictionary<string, Color>
                {
                    ["Chart.Cpu"] = Colors.LightSkyBlue,
                    ["Chart.Memory"] = Colors.Plum,
                    ["Chart.Graphics"] = Colors.MediumTurquoise,
                    ["Chart.Disk"] = Colors.YellowGreen,
                    ["Chart.Receive"] = Colors.LightSalmon,
                    ["Chart.Send"] = Colors.Gold
                };
                result.SetResult(baseline.Keys.Cast<string>().Where(key => !palette.Contains(key))
                    .Concat(expected.Where(pair => (palette[pair.Key] as SolidColorBrush)?.Color != pair.Value)
                        .Select(pair => pair.Key)).ToArray());
            }
            catch (Exception ex) { result.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var errors = await result.Task;
        await Assert.That(errors.Length).IsEqualTo(0).Because(string.Join(", ", errors));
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
