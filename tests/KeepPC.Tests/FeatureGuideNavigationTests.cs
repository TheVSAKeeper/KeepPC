using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Testing;

namespace KeepPC.Tests;

public sealed class FeatureGuideNavigationTests
{
    [Test]
    public async Task OnlyMonitoringPagesStayInTheUpperGroup()
    {
        PackScheme.Ensure();
        using var services = App.ConfigureServices(new MemorySettings());
        var shell = (MonitorShellViewModel)services.GetService(typeof(MonitorShellViewModel))!;
        var upper = shell.Sections.TakeWhile(item => !item.StartsBottomGroup).Select(item => item.Key);
        await Assert.That(string.Join(",", upper)).IsEqualTo("monitor,sensors,processes,history,comparison");
        await Assert.That(shell.Sections.Single(item => item.StartsBottomGroup).Key).IsEqualTo("logs");
    }

    [Test]
    public async Task AboutOpensFeatureGuideAndRestoresItAsLastPage()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using (var services = App.ConfigureServices(store))
        {
            var shell = (MonitorShellViewModel)services.GetService(typeof(MonitorShellViewModel))!;
            await Assert.That(shell.Sections[^2].Key).IsEqualTo("features");
            await Assert.That(shell.Sections[^1].Key).IsEqualTo("about");
            shell.NavigateByKey("about");
            ((AboutViewModel)shell.Selected!.Content!).ShowFeaturesCommand.Execute(null);
            await Assert.That(shell.Selected?.Key).IsEqualTo("features");
        }
        using var reopened = App.ConfigureServices(store);
        var restored = (MonitorShellViewModel)reopened.GetService(typeof(MonitorShellViewModel))!;
        await Assert.That(restored.Selected?.Key).IsEqualTo("features");
    }

    [Test]
    [Arguments("processes", null, null, true)]
    [Arguments("sensors", null, null, true)]
    [Arguments("history", null, null, true)]
    [Arguments("comparison", null, null, true)]
    [Arguments("diagnostics", null, null, true)]
    [Arguments("monitor", null, "ram", true)]
    [Arguments("monitor", null, "unknown", false)]
    [Arguments("settings", "sampling", null, true)]
    [Arguments("settings", "unknown", null, false)]
    [Arguments("unknown", null, null, false)]
    public async Task FeatureGuideActionsReachTheirContext(string page, string? section, string? resource, bool available)
    {
        PackScheme.Ensure();
        using var services = App.ConfigureServices(new MemorySettings());
        var shell = (MonitorShellViewModel)services.GetService(typeof(MonitorShellViewModel))!;
        shell.Dashboard.Display(ShellTests.Report(Guid.NewGuid(), 1, 2));
        shell.Preferences.Sections.Filter("тема");
        shell.NavigateByKey("features");
        var guide = (FeatureGuideViewModel)shell.Selected!.Content!;
        guide.NavigateCommand.Execute(new FeatureGuideAction("Открыть", page, section, resource));
        await Assert.That(shell.Selected?.Key).IsEqualTo(available ? page : "features");
        await Assert.That(guide.HasFeedback).IsEqualTo(!available);
        if (available && section != null)
        {
            await Assert.That(shell.Preferences.Sections.Selected?.Key).IsEqualTo(section);
            await Assert.That(shell.Preferences.Sections.Query).IsEqualTo("");
        }
        if (available && resource != null)
            await Assert.That(shell.Dashboard.Selected?.Metric.Key).IsEqualTo(resource);
    }
}
