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
        await Assert.That(about.Releases.All(r => r.Changes.Length > 0 && r.Changes.All(c => !c.Contains('`')))).IsTrue();
    }
}
