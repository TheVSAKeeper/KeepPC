using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;
using KeepShell.Testing;
using KeepShell.ViewModels;

namespace KeepPC.Tests;

public sealed class PreferencesTests
{
    [Test]
    public async Task ElevationIsOptInAndOnlyForOrdinaryLaunches()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using var themes = new ThemeSelectionViewModel(store);
        var preferences = new PreferencesViewModel(store, themes);
        await Assert.That(preferences.StartElevated).IsFalse();
        preferences.StartElevated = true;
        var reopened = new PreferencesViewModel(store, themes);
        await Assert.That(reopened.StartElevated).IsTrue();
        await Assert.That(KeepPC.Wpf.AdministratorStart.ShouldRequest(reopened.StartElevated, false, [])).IsTrue();
        await Assert.That(KeepPC.Wpf.AdministratorStart.ShouldRequest(true, true, [])).IsFalse();
        await Assert.That(KeepPC.Wpf.AdministratorStart.ShouldRequest(true, false, ["--administrator"])).IsFalse();
        await Assert.That(KeepPC.Wpf.AdministratorStart.ShouldRequest(true, false, ["--gallery", "test"])).IsFalse();
        reopened.ResetSectionCommand.Execute("window");
        await Assert.That(reopened.StartElevated).IsFalse();
        var start = KeepPC.Wpf.AdministratorStart.CreateRequest(@"C:\Program Files\KeepPC\KeepPC.exe");
        await Assert.That(start.Verb).IsEqualTo("runas");
        await Assert.That(start.UseShellExecute).IsTrue();
        await Assert.That(start.ArgumentList.Single()).IsEqualTo("--administrator");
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
            WholeSession = true,
            RecognizeLaunches = true,
            Pinned = true,
            LeaderCount = 5,
            LeaderPid = false,
            DenseLeaders = true,
            CompactProcesses = true,
            ShowTimeline = false,
            MiniCharts = false
        };
        settings.Sections.Restore("sampling");
        var reopened = new PreferencesViewModel(store, themes);
        await Assert.That(reopened.BackgroundDiagnostics).IsTrue();
        await Assert.That(reopened.PeriodSeconds).IsEqualTo(5);
        await Assert.That(reopened.RetentionMinutes).IsEqualTo(30);
        await Assert.That(reopened.WholeSession).IsTrue();
        await Assert.That(reopened.RecognizeLaunches).IsTrue();
        await Assert.That(reopened.Sections.SelectedPath).IsEqualTo("sampling");
        reopened.ResetSectionCommand.Execute("sampling");
        var reset = new PreferencesViewModel(store, themes);
        await Assert.That(reset.BackgroundDiagnostics).IsFalse();
        await Assert.That(reset.PeriodSeconds).IsEqualTo(1);
        await Assert.That(reset.RetentionMinutes).IsEqualTo(15);
        await Assert.That(reset.WholeSession).IsFalse();
        await Assert.That(reset.RecognizeLaunches).IsFalse();
        await Assert.That(reset.Pinned).IsTrue();
        await Assert.That(reset.MiniCharts).IsFalse();
        await Assert.That(reset.ShowTimeline).IsFalse();
        await Assert.That(reset.CompactProcesses).IsTrue();
        await Assert.That(reset.LeaderCount).IsEqualTo(5);
        await Assert.That(reset.LeaderPid).IsFalse();
        await Assert.That(reset.DenseLeaders).IsTrue();
        foreach (var section in reset.Sections.Items)
            reset.ResetSectionCommand.Execute(section.Key);
        await Assert.That(reset.Pinned).IsFalse();
        await Assert.That(reset.MiniCharts).IsTrue();
        await Assert.That(reset.ShowTimeline).IsTrue();
        await Assert.That(reset.CompactProcesses).IsFalse();
    }
}
