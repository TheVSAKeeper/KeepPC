using System.Reflection;
using System.Windows;
using System.Windows.Media;
using KeepPC.Wpf.Themes;
using KeepPC.Core;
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
    internal sealed class ClipboardDouble : IClipboardService
    {
        public string? Text { get; set; }
        public bool TrySetText(string? text) => (Text = text) != null;
    }

    internal static HistoryReport Report(Guid session, params int[] numbers)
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
        await Assert.That(dashboard.Rows.Single(r => r.Subtitle == "Card").Value).Contains($"{37:0.0} °C");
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
            Anomalies = p.Sequence == 1 ? [new(AnomalySeverity.Warning, "cpu", "Высокая нагрузка"), new(AnomalySeverity.Warning, "ram", "Мало памяти")] : [],
            Cpu = p.Cpu with { Processors = p.Sequence == 1 ? [new(0, 1, 22)] : [new(0, 0, 42), new(0, 1, 31)] }
        }).ToArray();
        dashboard.Display(report with { Samples = points });
        dashboard.Seek(0);
        await Assert.That(dashboard.SampleHint).Contains("Предупреждения: 2").And.Contains("Высокая нагрузка").And.Contains("Мало памяти");
        await Assert.That(dashboard.Chart!.Processors[0].Values[0]).IsNull();
        await Assert.That(dashboard.Chart.Processors[1].Values[0]).IsEqualTo(22d);
        dashboard.NextModeCommand.Execute(null);
        await Assert.That(dashboard.Chart.Processors.Count).IsEqualTo(0);
        await Assert.That(dashboard.Chart.Cursor).IsEqualTo(0);
        dashboard.Seek(1);
        await Assert.That(dashboard.SampleHint).DoesNotContain("Предупреждения");
        await Assert.That(dashboard.Paused).IsTrue();
    }

    [Test]
    public async Task HiddenResourcesPersistAndNeverLeaveAnEmptyMonitor()
    {
        var store = new MemorySettings();
        var report = Report(Guid.NewGuid(), 1, 2);
        report = report with
        {
            Samples = report.Samples.Select(p => p with
            {
                Devices = new([new("LAN;1", 42, 0)], [])
            }).ToArray()
        };
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new(), store);
        dashboard.Display(report);
        dashboard.Seek(0);
        dashboard.SetResource(dashboard.Selected!, false);
        await Assert.That(dashboard.Heading).IsEqualTo("Память");
        await Assert.That(dashboard.Cursor).IsEqualTo(0);
        await Assert.That(dashboard.Paused).IsTrue();
        dashboard.SetResource(dashboard.Selected!, false);
        dashboard.SetResource(dashboard.Selected!, false);
        await Assert.That(dashboard.Rows.Single().Title).IsEqualTo("LAN;1");
        var reopened = new DashboardViewModel(new ClipboardDouble(), new(), store);
        reopened.Display(report);
        await Assert.That(reopened.Rows.Single().Title).IsEqualTo("LAN;1");
        reopened.Display(Report(report.SessionId, 3));
        await Assert.That(reopened.Rows.Single().Title).IsEqualTo("Процессор");
        reopened.SetResource(reopened.Resources[^1], true);
        await Assert.That(reopened.Rows.Count).IsEqualTo(2);
        reopened.SetResource(reopened.Rows[0], false);
        reopened.ShowAllResources();
        await Assert.That(reopened.Rows.Count).IsEqualTo(2);
    }

    [Test]
    public async Task ResourceOptionsAreLocalAndIndependentOfMainPlot()
    {
        var store = new MemorySettings();
        var report = Report(Guid.NewGuid(), 1);
        report = report with
        {
            Samples = [report.Samples[0] with
        {
            PhysicalDisks = [new("0", 8, 2, null, 50), new("1", 7, 3, null, 25)]
        }]
        };
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new(), store);
        dashboard.Display(report);
        var disk = dashboard.Rows[2];
        dashboard.Selected = disk;
        dashboard.Seek(0);
        disk.MiniOverride = false;
        disk.ShowValue = false;
        dashboard.SetMiniMode(disk, "read");
        await Assert.That(disk.MiniChart!.Values.Single()).IsEqualTo(8d);
        await Assert.That(dashboard.Chart!.Values.Single()).IsEqualTo(50d);
        await Assert.That(dashboard.Paused).IsTrue();
        var reopened = new DashboardViewModel(new ClipboardDouble(), new(), store);
        reopened.Display(report);
        await Assert.That(reopened.Rows[2].MiniOverride).IsFalse();
        await Assert.That(reopened.Rows[2].ShowValue).IsFalse();
        await Assert.That(reopened.Rows[2].Value).Contains($"{8:0.0} МБ/с");
        await Assert.That(reopened.Rows[3].MiniOverride).IsNull();
        await Assert.That(reopened.Rows[3].ShowValue).IsTrue();
        await Assert.That(reopened.Rows[3].Value).IsEqualTo($"{25:0.0} %");
    }

    [Test]
    public async Task NetworkModesPreservePauseAndReportHoveredSample()
    {
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new());
        var report = Report(Guid.NewGuid(), 1, 2);
        dashboard.Display(report with
        {
            Samples = report.Samples.Select(p => p with
            {
                Devices = new([new("LAN", p.Sequence * 1000, p.Sequence * 3000)], [])
            }).ToArray()
        });
        dashboard.Selected = dashboard.Rows.Single(r => r.Title == "LAN");
        dashboard.Seek(0);
        await Assert.That(dashboard.Chart!.Reading(1)).Contains($"Приём {2:0.0} кбит/с   Отправка {6:0.0} кбит/с");
        dashboard.CycleMode(-1);
        await Assert.That(dashboard.Current).IsEqualTo($"{4:0.0} кбит/с");
        dashboard.CycleMode(-1);
        await Assert.That(dashboard.ModeLabel).IsEqualTo("Отправка");
        await Assert.That(dashboard.Chart!.Maximum).IsEqualTo(6000d);
        await Assert.That(dashboard.Chart.Reading(1)).Contains($"Отправка   {6:0.0} кбит/с");
        await Assert.That(dashboard.Cursor).IsEqualTo(0);
        await Assert.That(dashboard.Paused).IsTrue();
        dashboard.CycleMode(1);
        dashboard.CycleMode(1);
        await Assert.That(dashboard.Chart!.Secondary.Count).IsEqualTo(2);
    }

    [Test]
    public async Task CardsPersistPerResourceAndFollowHistory()
    {
        var store = new MemorySettings();
        var report = Report(Guid.NewGuid(), 1, 2);
        report = report with
        {
            Samples = report.Samples.Select(p => p with
            {
                PhysicalDisks = [new("0", p.Sequence, 2, null, 50)]
            }).ToArray()
        };
        var dashboard = new DashboardViewModel(new ClipboardDouble(), new(), store);
        dashboard.Display(report);
        dashboard.Selected = dashboard.Rows[^1];
        dashboard.SetCard(dashboard.Rows[^1].Fields.Cards.Single(c => c.Key == "write"), false);
        dashboard.SetCard(dashboard.Rows[^1].Fields.Cards.Single(c => c.Key == "transfer"), true);
        var reopened = new DashboardViewModel(new ClipboardDouble(), new(), store);
        reopened.Display(report);
        await Assert.That(reopened.Selected).IsEqualTo(reopened.Rows[^1]);
        reopened.Seek(0);
        await Assert.That(reopened.Cards.Single(c => c.Title == "Суммарно").Value).IsEqualTo($"{3:0.0} МБ/с");
        await Assert.That(reopened.Cards.Any(c => c.Title == "Запись")).IsFalse();
        reopened.CycleMode(1);
        await Assert.That(reopened.Current).IsEqualTo($"{1:0.0} МБ/с");
        reopened.Seek(1);
        await Assert.That(reopened.Current).IsEqualTo($"{2:0.0} МБ/с");
        reopened.CycleMode(-1);
        reopened.CycleMode(-1);
        await Assert.That(reopened.ModeLabel).IsEqualTo("Суммарно");
        reopened.ToggleRangeCommand.Execute(null);
        var restored = new DashboardViewModel(new ClipboardDouble(), new(), store);
        restored.Display(report);
        await Assert.That(restored.ModeLabel).IsEqualTo("Суммарно");
        await Assert.That(restored.LeaderLabel).IsEqualTo("Все диски");
        await Assert.That(restored.RangeLabel).IsEqualTo("5 мин");
    }

    [Test]
    public async Task PausedSampleRetainsIdentityUntilItExpires()
    {
        var clipboard = new ClipboardDouble();
        var dashboard = new DashboardViewModel(clipboard, new(null));
        var report = Report(Guid.NewGuid(), 1, 2);
        dashboard.Display(report);
        dashboard.Seek(0);
        dashboard.Display(Report(report.SessionId, 1, 2, 3));
        dashboard.CopyCommand.Execute(null);
        await Assert.That(clipboard.Text).IsNull();
        await Assert.That(dashboard.Footer).Contains("CLI");
        clipboard.Text = null;
        dashboard.Display(Report(report.SessionId, 2, 3, 4));
        dashboard.CopyCommand.Execute(null);
        await Assert.That(clipboard.Text).IsNull();
        dashboard.TogglePauseCommand.Execute(null);
        await Assert.That(dashboard.Current).IsEqualTo($"{4:0.0} %");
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
        await Assert.That(dashboard.Current).IsEqualTo($"{1:0.0} %");
    }

    [Test]
    public async Task ShiftFreezesDisplayButKeepsSamplesAndManualSelection()
    {
        PackScheme.Ensure();
        using var services = App.ConfigureServices(new MemorySettings());
        var shell = (MonitorShellViewModel)services.GetService(typeof(MonitorShellViewModel))!;
        var dashboard = shell.Dashboard;
        var id = Guid.NewGuid();
        dashboard.Display(Report(id, 1, 2));
        shell.ShiftHeld = true;
        dashboard.Display(Report(id, 1, 2, 3));
        await Assert.That(dashboard.Current).IsEqualTo($"{2:0.0} %");
        shell.ShiftHeld = false;
        await Assert.That(dashboard.Current).IsEqualTo($"{3:0.0} %");
        shell.ShiftHeld = true;
        dashboard.Seek(0);
        shell.ShiftHeld = false;
        await Assert.That(dashboard.Paused).IsTrue();
        await Assert.That(dashboard.Current).IsEqualTo($"{1:0.0} %");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ShiftAcrossProcessPagesRestoresPreviousPause(bool manual)
    {
        PackScheme.Ensure();
        using var services = App.ConfigureServices(new MemorySettings());
        var shell = (MonitorShellViewModel)services.GetService(typeof(MonitorShellViewModel))!;
        shell.NavigateByKey("processes");
        if (manual) shell.Processes.PauseCommand.Execute(null);
        shell.ShiftHeld = true;
        await Assert.That(shell.Processes.NeedsSample).IsFalse();
        shell.OpenComparisonCommand.Execute(null);
        await Assert.That(shell.Processes.Paused).IsTrue();
        shell.ShiftHeld = false;
        await Assert.That(shell.Processes.NeedsSample).IsEqualTo(!manual);
        await Assert.That(shell.Processes.Paused).IsEqualTo(manual);
    }

    [Test]
    public async Task LastPageRestoresProcessSampling()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using (var services = App.ConfigureServices(store))
        {
            var shell = (MonitorShellViewModel)services.GetService(typeof(MonitorShellViewModel))!;
            shell.NavigateByKey("processes");
        }
        using var reopened = App.ConfigureServices(store);
        var restored = (MonitorShellViewModel)reopened.GetService(typeof(MonitorShellViewModel))!;
        await Assert.That(restored.Processes.NeedsSample).IsTrue();
        await Assert.That(restored.IsProcesses).IsTrue();
        await Assert.That(restored.EffectivePageHeader).IsNull();
        restored.Processes.PauseCommand.Execute(null);
        await Assert.That(restored.Processes.Paused).IsTrue();
        await Assert.That(restored.Dashboard.Paused).IsFalse();
        await Assert.That(restored.Footer).IsEqualTo(restored.Processes.Status);
        restored.OpenComparisonCommand.Execute(null);
        await Assert.That(restored.IsComparison).IsTrue();
        await Assert.That(restored.Processes.Comparing).IsTrue();
        await Assert.That(restored.Processes.Active).IsTrue();
        restored.ChooseProcessesCommand.Execute(null);
        await Assert.That(restored.IsProcesses).IsTrue();
        await Assert.That(restored.Processes.Comparing).IsFalse();
        restored.NavigateByKey("monitor");
        await Assert.That(restored.IsProcesses).IsFalse();
        await Assert.That(restored.Footer).IsEqualTo(restored.Dashboard.Footer);
    }

    [Test]
    public async Task TitleButtonsRememberVisibilityWithoutChangingTheSelectedTheme()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using var themes = new ThemeSelectionViewModel(store);
        var preferences = new PreferencesViewModel(store, themes);
        var button = new TitleThemeButton(ThemeManager.DefaultDark, store, () => { });
        var before = themes.CurrentKey;
        button.Visible = false;
        preferences.ShowTitleThemes = false;
        var reopened = new PreferencesViewModel(store, themes);
        await Assert.That(reopened.ShowTitleThemes).IsFalse();
        await Assert.That(new TitleThemeButton(ThemeManager.DefaultDark, store, () => { }).Visible).IsFalse();
        await Assert.That(new TitleThemeButton(ThemeManager.DefaultLight, store, () => { }).Visible).IsTrue();
        await Assert.That(themes.CurrentKey).IsEqualTo(before);
    }

    [Test]
    public async Task ThemeManagerSharesSelectionAndRemembersPackageUpdatePreference()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using (var services = App.ConfigureServices(store))
        {
            var preferences = (PreferencesViewModel)services.GetService(typeof(PreferencesViewModel))!;
            var manager = preferences.ThemePacks!;
            await Assert.That(manager.HasCatalog && manager.HasUpdateService && manager.CanRestartApp).IsTrue();
            await Assert.That(manager.OpenCatalogCommand.CanExecute(null)).IsTrue();
            await Assert.That(manager.InstallZipCommand.CanExecute(null)).IsTrue();
            await Assert.That(preferences.Themes).IsSameReferenceAs(services.GetService(typeof(ThemeSelectionViewModel)));
            manager.AutoDownloadUpdates = true;
        }
        using var reopened = App.ConfigureServices(store);
        var restored = (ThemePacksViewModel)reopened.GetService(typeof(ThemePacksViewModel))!;
        await Assert.That(restored.AutoDownloadUpdates).IsTrue();
    }

    [Test]
    public async Task ShellCompositionAndViewsAreValid()
    {
        PackScheme.Ensure();
        using var services = App.ConfigureServices(new MemorySettings());
        var missing = ViewPairRule.MissingViews(typeof(App).Assembly,
            type => type == typeof(DashboardViewModel) || type == typeof(PreferencesViewModel) ||
                type == typeof(ProcessComparison) || type == typeof(ProcessesViewModel) || type == typeof(AboutViewModel) || type == typeof(DeferredPage));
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
            BackgroundDiagnostics = true,
            RetentionMinutes = 30,
            Pinned = true,
            CompactProcesses = true,
            ShowTimeline = false,
            MiniCharts = false
        };
        settings.Sections.Restore("sampling");
        var reopened = new PreferencesViewModel(store, themes);
        await Assert.That(reopened.BackgroundDiagnostics).IsTrue();
        await Assert.That(reopened.PeriodSeconds).IsEqualTo(5);
        await Assert.That(reopened.RetentionMinutes).IsEqualTo(30);
        await Assert.That(reopened.Sections.SelectedPath).IsEqualTo("sampling");
        reopened.ResetSectionCommand.Execute("sampling");
        var reset = new PreferencesViewModel(store, themes);
        await Assert.That(reset.BackgroundDiagnostics).IsFalse();
        await Assert.That(reset.PeriodSeconds).IsEqualTo(1);
        await Assert.That(reset.RetentionMinutes).IsEqualTo(15);
        await Assert.That(reset.Pinned).IsTrue();
        await Assert.That(reset.MiniCharts).IsFalse();
        await Assert.That(reset.ShowTimeline).IsFalse();
        await Assert.That(reset.CompactProcesses).IsTrue();
        foreach (var section in reset.Sections.Items)
            reset.ResetSectionCommand.Execute(section.Key);
        await Assert.That(reset.Pinned).IsFalse();
        await Assert.That(reset.MiniCharts).IsTrue();
        await Assert.That(reset.ShowTimeline).IsTrue();
        await Assert.That(reset.CompactProcesses).IsFalse();
    }

    [Test]
    public async Task CollectorExportOmitsExceptionDetails()
    {
        var journal = new UnhandledExceptionJournal();
        journal.Record("private-source", new InvalidOperationException("private-message"), false);
        var source = new MonitorBundleSource(new DashboardViewModel(new ClipboardDouble(), new()), journal);
        var entries = source.Collect().ToArray();
        await Assert.That(entries.Single(item => item.Name == "keeppc/exceptions.txt").Text).IsEqualTo("recorded=1\nunhandled=1\n");
        await Assert.That(entries.Any(item => item.Text.Contains("private-", StringComparison.Ordinal))).IsFalse();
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
        await Assert.That(card.Rows[^1].Value).IsEqualTo("7");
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
    public async Task RequiredSegmentsKeepTheCurrentValueAfterDeselection()
    {
        var result = new TaskCompletionSource<int[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var segments = new Wpf.Views.RequiredSegments { ItemsSource = new[] { 15, 30, 60 }, SelectedIndex = 1 };
                segments.UnselectAll();
                int restored = segments.SelectedIndex;
                segments.SelectedIndex = 2;
                int changed = segments.SelectedIndex;
                segments.ItemsSource = Array.Empty<int>();
                result.SetResult([restored, changed, segments.SelectedIndex]);
            }
            catch (Exception ex) { result.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await Assert.That(await result.Task).IsEquivalentTo(new[] { 1, 2, -1 });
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
