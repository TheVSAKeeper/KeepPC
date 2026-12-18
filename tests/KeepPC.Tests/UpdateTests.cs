using System.IO.Compression;
using System.Security.Cryptography;
using KeepPC.Updates;
using KeepShell.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace KeepPC.Tests;

public sealed class UpdateTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DesktopUsesOneArchiveAndStandaloneCliUsesOnlyExe(bool desktop)
    {
        var options = ProductInstallation.Options(desktop);
        await Assert.That(options.Check.ExactAssetName).IsEqualTo(desktop ? null : "keeppc.exe");
        await Assert.That(options.Check.CompanionAssets.Count).IsEqualTo(0);
        await Assert.That(options.AllowFrameworkDependentUpdate).IsTrue();
        await Assert.That(options.Check.ChecksumsAssetName).IsEqualTo("SHA256SUMS.txt");
        await Assert.That(options.ApplyMode).IsEqualTo(UpdateApplyMode.Notify);
        await Assert.That(options.Mirror?.Directory.AbsoluteUri).IsEqualTo("https://updates.keep2space.ru/keeppc/");
    }

    [Test]
    public async Task GitHubOutageFallsBackToMirrorAndRejectsInvalidSignature()
    {
        var services = new ServiceCollection();
        services.AddKeepShellUpdates(new UpdateEnvironment(UpdateKind.SingleFile, true, new Version(1, 2, 1)),
            ProductInstallation.Options(false));
        var requests = new List<Uri>();
        services.ConfigureHttpClientDefaults(client =>
            client.ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Insert(0, new MirrorProbe(requests))));
        using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<IReleaseSource>();
        await Assert.ThrowsAsync<UpdateException>(() => source.GetLatestReleaseAsync(CancellationToken.None));
        await Assert.That(requests.Select(uri => uri.AbsoluteUri).SequenceEqual([
            "https://api.github.com/repos/TheVSAKeeper/KeepPC/releases/latest",
            "https://updates.keep2space.ru/keeppc/index.json"
        ])).IsTrue();
    }

    private sealed class MirrorProbe(List<Uri> requests) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            return Task.FromResult(uri.Host == "api.github.com"
                ? new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage { Content = new StringContent("""{"payload":"e30=","signature":"AA=="}""") });
        }
    }

    [Test]
    public async Task EmbeddedCliNeverReplacesAnotherFile()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string desktop = Path.Combine(folder.FullName, "KeepPC.Desktop.exe");
            var paths = new InstallationPaths(desktop, Path.Combine(folder.FullName, "profile"));
            string target = paths.Cli;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, "other");
            using var stream = new MemoryStream([1, 2]);
            await Assert.ThrowsAsync<IOException>(() => Task.Run(() => BundledCli.Ensure(paths, stream)));
            await Assert.That(await File.ReadAllTextAsync(target)).IsEqualTo("other");
        }
        finally { folder.Delete(true); }
    }

    [Test]
    public async Task InstallationsSharePreferencesButNeverCliOrTransaction()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var installed = new InstallationPaths(Path.Combine(root.FullName, "KeepPC.exe"), root.FullName);
            var second = new InstallationPaths(Path.Combine(root.FullName, "copy", "KeepPC.exe"), root.FullName);
            await Assert.That(installed.Data).IsEqualTo(second.Data);
            await Assert.That(installed.Cli).IsNotEqualTo(second.Cli);
            await Assert.That(installed.Update).IsNotEqualTo(second.Update);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "KeepPC.Desktop.dll"), installed.Desktop);
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"));
            BundledCli.Ensure(installed, stream);
            await Assert.That(ProductInstallation.VersionOf(installed.Cli)).IsEqualTo(ProductInstallation.VersionOf(installed.Desktop));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "portable"), "");
            var portable = new InstallationPaths(installed.Desktop);
            await Assert.That(portable.Data).IsEqualTo(Path.Combine(root.FullName, "data"));
            await Assert.That(portable.Update).IsEqualTo(Path.Combine(portable.Data, "update"));
            Directory.CreateDirectory(Path.GetDirectoryName(portable.Cli)!);
            File.Copy(installed.Cli, portable.Cli);
            await Assert.That(ProductInstallation.FromCli(portable.Cli).Desktop).IsEqualTo(installed.Desktop);
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task VerifiedArchiveUpdatesBothComponentsOrNeither(bool correctHash)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var desktop = Path.Combine(folder.FullName, "KeepPC.Desktop.exe");
            var cli = Path.Combine(folder.FullName, "keeppc.exe");
            var zip = Path.Combine(folder.FullName, "bundle.zip");
            var version = ProductInstallation.VersionOf(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"))!;
            await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "KeepPC.Desktop", "keeppc" })
                    await archive.CreateEntryFromFileAsync(Path.Combine(AppContext.BaseDirectory, name + ".dll"), name + ".exe");
            }
            await File.WriteAllTextAsync(desktop, "old desktop");
            await File.WriteAllTextAsync(cli, "old cli");
            var hash = correctHash ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zip))) : new string('0', 64);
            var variant = new UpdateVariant(UpdateKind.Directory, "x64", true, 11, "release.zip", hash, new FileInfo(zip).Length);
            var candidate = new UpdateCandidate(version, $"v{version}", variant, zip, "", "");
            var downloader = new UpdateDownloader(new ArchiveSource());
            var current = new Version(0, 1, 0);
            var components = new ComponentInstaller(downloader, desktop, current, [new UpdateComponent("keeppc.exe", cli)],
                new InstallationPaths(desktop).Update);
            var installer = new PackageInstaller(new(desktop, cli), components, downloader, current);
            if (correctHash)
            {
                await installer.PrepareAsync(candidate, null, CancellationToken.None);
                using (components.OpenSession()) await Assert.That(components.Apply()).IsFalse();
                await Assert.That(components.Apply()).IsTrue();
                await Assert.That(ProductInstallation.FromCli(cli).Desktop).IsEqualTo(desktop);
                await Assert.That(ProductInstallation.VersionOf(cli)).IsEqualTo(version);
            }
            else
            {
                await Assert.ThrowsAsync<UpdateException>(() => installer.PrepareAsync(candidate, null, CancellationToken.None));
                await Assert.That(installer.ReadPending()).IsNull();
                await Assert.That(await File.ReadAllTextAsync(desktop)).IsEqualTo("old desktop");
                await Assert.That(await File.ReadAllTextAsync(cli)).IsEqualTo("old cli");
            }
        }
        finally { folder.Delete(true); }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task PublishedBundlePreservesEdition(bool portable)
    {
        var path = Environment.GetEnvironmentVariable("KEEPPC_RELEASE_DIR");
        if (string.IsNullOrEmpty(path)) { Skip.Test("Requires a packaged release."); return; }
        var manifest = ReleaseManifest.Parse(await File.ReadAllTextAsync(Path.Combine(path, "update-manifest.json")))!;
        var variant = manifest.Select(UpdateKind.Directory, "x64", portable, 11)!;
        var suffix = portable ? "-portable.zip" : ".zip";
        await Assert.That(variant.AssetName).IsEqualTo($"KeepPC-v{manifest.Version.ToString(3)}-win-x64{suffix}");
        var archive = Path.Combine(path, variant.AssetName);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await ZipFile.ExtractToDirectoryAsync(archive, folder.FullName);
            var cli = Path.Combine(folder.FullName, "keeppc.exe");
            var product = ProductInstallation.FromCli(cli);
            if (!portable)
            {
                using var embedded = File.OpenRead(cli);
                var paths = BundledCli.PrepareStartup(product.Desktop!, embedded, Path.Combine(folder.FullName, "profile"));
                await Assert.That(File.Exists(paths.Cli)).IsFalse();
                await Assert.That(ProductInstallation.FromDesktop(product.Desktop!).Cli).IsEqualTo(cli);
            }
            await Assert.That(product.SelfContained).IsEqualTo(portable);
            var services = new ServiceCollection();
            var current = new Version(0, 1, 0);
            product.Register(services, new UpdateEnvironment(UpdateKind.Directory, portable, current, executablePath: cli));
            services.AddSingleton<IReleaseSource>(new ArchiveSource());
            using var provider = services.BuildServiceProvider();
            var installer = provider.GetRequiredService<IUpdateInstaller>();
            var components = provider.GetRequiredService<ComponentInstaller>();
            var candidate = new UpdateCandidate(manifest.Version, $"v{manifest.Version}", variant, archive, "", "");
            await installer.PrepareAsync(candidate, null, CancellationToken.None);
            await Assert.That(components.Apply()).IsTrue();
            await Assert.That(ProductInstallation.FromCli(cli).SelfContained).IsEqualTo(portable);
            await Assert.That(ProductInstallation.VersionOf(cli)).IsEqualTo(ProductInstallation.VersionOf(product.Desktop));
        }
        finally { folder.Delete(true); }
    }

    private sealed class ArchiveSource : IReleaseSource
    {
        public Task DownloadFileAsync(string url, string destinationPath, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            File.Copy(url, destinationPath);
            return Task.CompletedTask;
        }

        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> DownloadTextAsync(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
