using KeepPC.Wpf;
using KeepShell.Automation;

namespace KeepPC.Tests;

public sealed class GalleryPageTests
{
    [Test]
    [Arguments("overview", "overview", "")]
    [Arguments("Network,overview,NETWORK,missing", "network,overview", "missing")]
    [Arguments("theme-catalog", "theme-catalog", "")]
    public async Task RequestedPagesKeepTheirOrder(string requested, string expected, string rejected)
    {
        var unknown = new List<string>();
        var pages = GalleryPages.Resolve(GalleryArguments.Split(requested), unknown);
        await Assert.That(string.Join(',', pages.Select(name => GalleryPages.Get(name).Name))).IsEqualTo(expected);
        await Assert.That(string.Join(',', unknown)).IsEqualTo(rejected);
    }

    [Test]
    [Arguments("")]
    [Arguments("unknown")]
    public async Task DefaultGalleryExcludesOnlineCatalog(string requested)
    {
        var unknown = new List<string>();
        var pages = GalleryPages.Resolve(GalleryArguments.Split(requested), unknown);
        await Assert.That(pages.SequenceEqual(GalleryPages.StandardCases.Select(c => c.Name))).IsTrue();
        await Assert.That(pages.Contains("theme-catalog")).IsFalse();
        await Assert.That(string.Join(',', unknown)).IsEqualTo(requested);
    }
}
