using KeepPC.Wpf.ViewModels;
using KeepShell.Updates;
using KeepPC.Updates;

namespace KeepPC.Tests;

public sealed class UpdateTests
{
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task ReleasePlanIncludesOnlyInstalledComponents(bool desktop, bool cli)
    {
        var check = ProductInstallation.Options(desktop, cli).Check;
        await Assert.That(check.ExactAssetName).IsEqualTo(desktop ? null : "keeppc.exe");
        await Assert.That(check.CompanionAssets.Count).IsEqualTo(desktop && cli ? 1 : 0);
        if (desktop && cli) await Assert.That(check.CompanionAssets.Single()).IsEqualTo("keeppc.exe");
    }

    [Test]
    public async Task DesktopSelectsOnlyItsPortableArchitecture()
    {
        var options = UpdatePreferences.Defaults();
        const string expected = "KeepPC-v1.0.0-win-x64-portable.exe";
        ReleaseInfo release = new("v1.0.0", UpdatePreferences.Releases, "", false, false,
        [
            new("keeppc.exe", "", 1),
            new("KeepPC-v1.0.0-win-arm64-portable.exe", "", 1),
            new("KeepPC-v1.0.0-win-x64.exe", "", 1),
            new(expected, "", 1)
        ]);
        var match = AssetNaming.Select(release, UpdateKind.SingleFile, "x64", true, options.Check.AssetNaming!);
        await Assert.That(match?.AssetName).IsEqualTo(expected);
        await Assert.That(options.Check.ChecksumsAssetName).IsEqualTo("SHA256SUMS.txt");
        await Assert.That(options.ApplyMode).IsEqualTo(UpdateApplyMode.Notify);
    }
}
