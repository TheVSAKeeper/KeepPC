using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Testing;

namespace KeepPC.Tests;

public sealed class AboutTests
{
    [Test]
    public async Task BundledHistoryContainsCurrentVersionAndReadableNotes()
    {
        using var services = App.ConfigureServices(new MemorySettings());
        var about = (AboutViewModel)services.GetService(typeof(AboutViewModel))!;
        await Assert.That(about.Version).IsEqualTo("KeepPC " + about.Releases[0].Version);
        await Assert.That(about.Releases.All(r => r.Groups.Count > 0)).IsTrue();
        var groups = about.Releases.SelectMany(r => r.Groups).ToArray();
        await Assert.That(groups.Any(g => g.HasTitle)).IsTrue();
        await Assert.That(groups.SelectMany(g => g.Items).Any(i => i.Details.Count > 0)).IsTrue();
        await Assert.That(groups.All(g => g.Items.All(i => !i.Summary.Contains('`')))).IsTrue();
    }
}
