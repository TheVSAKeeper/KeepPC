using System.Buffers.Binary;
using System.IO.Compression;
using KeepPC.Updates;
using KeepShell.Updates;

namespace KeepPC.Tests;

public sealed class InstallationMigrationTests
{
    [Test]
    [Arguments("flat")]
    [Arguments("split")]
    public async Task DeveloperFilesRemainUnmarked(string layout)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = layout == "split" ? Directory.CreateDirectory(Path.Combine(root.FullName, "desktop")) : root;
            var desktop = Path.Combine(folder.FullName, "KeepPC.Desktop.exe");
            CopyBuild("KeepPC.Desktop", desktop);
            var cli = Path.Combine(root.FullName, "keeppc.exe");
            CopyBuild("keeppc", cli);

            var paths = BundledCli.PrepareStartup(desktop, null, Path.Combine(root.FullName, "profile"));

            await Assert.That(paths.Portable).IsFalse();
            await Assert.That(File.Exists(cli)).IsTrue();
            await Assert.That(File.Exists(paths.Cli)).IsFalse();
        }
        finally { root.Delete(true); }
    }

    [Test]
    public async Task CompressedCliInstallsOnceAndKeepsOriginalBytes()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var desktop = Path.Combine(root.FullName, "KeepPC.exe");
            CopyBuild("KeepPC.Desktop", desktop);
            var profile = Path.Combine(root.FullName, "profile");
            var original = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"));
            using var compressed = new MemoryStream();
            await using (var writer = new BrotliStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                await writer.WriteAsync(original);
            compressed.Position = 0;
            using var reader = new BrotliStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            var installed = BundledCli.PrepareStartup(desktop, reader, profile);
            await Assert.That((await File.ReadAllBytesAsync(installed.Cli)).AsSpan().SequenceEqual(original)).IsTrue();

            compressed.Position = 0;
            using var next = new BrotliStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            BundledCli.PrepareStartup(desktop, next, profile);
            await Assert.That(compressed.Position).IsEqualTo(0L);
        }
        finally { root.Delete(true); }
    }

    [Test]
    public async Task ManualUpgradeLeavesOlderCliUnavailable()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var desktop = Path.Combine(root.FullName, "KeepPC.exe");
            CopyBuild("KeepPC.Desktop", desktop);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "portable"), "");
            var paths = new InstallationPaths(desktop);
            Directory.CreateDirectory(Path.GetDirectoryName(paths.Cli)!);
            var original = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"));
            var signature = original.AsSpan().IndexOf(Convert.FromHexString("BD04EFFE00000100"));
            BinaryPrimitives.WriteUInt32LittleEndian(original.AsSpan(signature + 8), 0);
            await File.WriteAllBytesAsync(paths.Cli, original);
            await Assert.That(ProductInstallation.VersionOf(paths.Cli)).IsNotEqualTo(ProductInstallation.VersionOf(desktop));
            using var embedded = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"));

            await Assert.ThrowsAsync<IOException>(() => Task.Run(() => BundledCli.PrepareStartup(desktop, embedded)));
            await Assert.That(ProductInstallation.FromDesktop(desktop).Cli).IsNull();
            await Assert.That(ProductInstallation.FromCli(paths.Cli).Desktop).IsNull();
            await Assert.That((await File.ReadAllBytesAsync(paths.Cli)).AsSpan().SequenceEqual(original)).IsTrue();
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Arguments("wrong-source")]
    [Arguments("wrong-target")]
    [Arguments("second-desktop")]
    public async Task LegacyMigrationPreservesUnrelatedFiles(string conflict)
    {
        var release = Environment.GetEnvironmentVariable("KEEPPC_RELEASE_DIR");
        if (string.IsNullOrEmpty(release)) { Skip.Test("Requires a packaged release."); return; }
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var manifest = ReleaseManifest.Parse(await File.ReadAllTextAsync(Path.Combine(release, "update-manifest.json")))!;
            var variant = manifest.Select(UpdateKind.Directory, "x64", true, 11)!;
            await ZipFile.ExtractToDirectoryAsync(Path.Combine(release, variant.AssetName), root.FullName);
            var desktop = Path.Combine(root.FullName, "KeepPC.Desktop.exe");
            var profile = Path.Combine(root.FullName, "profile");
            var legacy = Path.Combine(root.FullName, "keeppc.exe");
            if (conflict == "wrong-target")
            {
                var target = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "cli")).FullName, "keeppc.exe");
                await File.WriteAllTextAsync(target, "foreign CLI");
                await Assert.ThrowsAsync<IOException>(() => Task.Run(() => BundledCli.PrepareStartup(desktop, null, profile)));
                await Assert.That(await File.ReadAllTextAsync(target)).IsEqualTo("foreign CLI");
            }
            else
            {
                if (conflict == "wrong-source") await File.WriteAllTextAsync(legacy, "foreign CLI");
                else CopyBuild("KeepPC.Desktop", Path.Combine(root.FullName, "other.exe"));
                await Assert.That(BundledCli.PrepareStartup(desktop, null, profile).Portable).IsFalse();
            }
            await Assert.That(File.Exists(Path.Combine(root.FullName, "portable"))).IsFalse();
            await Assert.That(File.Exists(legacy)).IsTrue();
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Arguments("idle")]
    [Arguments("pending")]
    [Arguments("foreign")]
    [Arguments("active")]
    public async Task FlatPortableMigratesAndDefersCleanupUntilStartup(string state)
    {
        var release = Environment.GetEnvironmentVariable("KEEPPC_RELEASE_DIR");
        if (string.IsNullOrEmpty(release)) { Skip.Test("Requires a packaged release."); return; }
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var manifest = ReleaseManifest.Parse(await File.ReadAllTextAsync(Path.Combine(release, "update-manifest.json")))!;
            var variant = manifest.Select(UpdateKind.Directory, "x64", true, 11)!;
            await ZipFile.ExtractToDirectoryAsync(Path.Combine(release, variant.AssetName), root.FullName);
            var desktop = Path.Combine(root.FullName, "KeepPC.Desktop.exe");
            var legacy = Path.Combine(root.FullName, "keeppc.exe");
            var profile = Directory.CreateDirectory(Path.Combine(root.FullName, "profile")).FullName;
            var settings = Path.Combine(profile, "monitor.toml");
            await File.WriteAllTextAsync(settings, "from profile");
            var components = Directory.CreateDirectory(Path.Combine(root.FullName, "update", "components")).FullName;
            var transaction = Path.Combine(components, "transaction.lock");
            var session = Path.Combine(components, "session.lock");
            await File.WriteAllTextAsync(transaction, "");
            await File.WriteAllTextAsync(session, "");

            var paths = BundledCli.PrepareStartup(desktop, null, profile);
            await Assert.That(paths.Portable).IsTrue();
            await Assert.That(paths.Cli).IsEqualTo(Path.Combine(root.FullName, "cli", "keeppc.exe"));
            await Assert.That(ProductInstallation.FromCli(paths.Cli).Desktop).IsEqualTo(desktop);
            await Assert.That(File.Exists(transaction) && File.Exists(legacy)).IsTrue();
            var portableSettings = Path.Combine(paths.Data, "monitor.toml");
            await Assert.That(await File.ReadAllTextAsync(portableSettings)).IsEqualTo("from profile");
            await File.WriteAllTextAsync(portableSettings, "local");
            BundledCli.PrepareStartup(desktop, null, profile);
            await Assert.That(await File.ReadAllTextAsync(portableSettings)).IsEqualTo("local");
            await Assert.That(await File.ReadAllTextAsync(settings)).IsEqualTo("from profile");

            var protectedFile = Path.Combine(components, state == "pending" ? "ready.json" : "foreign.txt");
            if (state is "pending" or "foreign") await File.WriteAllTextAsync(protectedFile, state);
            if (state == "active")
            {
                using var owner = File.Open(session, FileMode.Open, FileAccess.Read, FileShare.Read);
                await Assert.ThrowsAsync<IOException>(() => Task.Run(() => BundledCli.FinalizeLegacyMigration(paths)));
            }
            else
            {
                BundledCli.FinalizeLegacyMigration(paths);
            }
            if (state is "pending" or "foreign")
            {
                await Assert.That(await File.ReadAllTextAsync(protectedFile)).IsEqualTo(state);
                File.Delete(protectedFile);
            }
            await Assert.That(File.Exists(legacy)).IsEqualTo(state != "idle");
            BundledCli.FinalizeLegacyMigration(paths);
            BundledCli.FinalizeLegacyMigration(paths);
            await Assert.That(File.Exists(legacy) || File.Exists(transaction) || File.Exists(session)).IsFalse();
            await Assert.That(ProductInstallation.FromDesktop(desktop).Cli).IsEqualTo(paths.Cli);
        }
        finally { root.Delete(true); }
    }

    [Test]
    public async Task PortablePackageExtractsInsideUpdateDirectory()
    {
        var release = Environment.GetEnvironmentVariable("KEEPPC_RELEASE_DIR");
        if (string.IsNullOrEmpty(release)) { Skip.Test("Requires a packaged release."); return; }
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var manifest = ReleaseManifest.Parse(await File.ReadAllTextAsync(Path.Combine(release, "update-manifest.json")))!;
            var variant = manifest.Select(UpdateKind.Directory, "x64", true, 11)!;
            var archive = Path.Combine(release, variant.AssetName);
            await ZipFile.ExtractToDirectoryAsync(archive, root.FullName);
            var desktop = Path.Combine(root.FullName, "KeepPC.Desktop.exe");
            var paths = BundledCli.PrepareStartup(desktop, null, Path.Combine(root.FullName, "profile"));
            var product = ProductInstallation.FromDesktop(desktop);
            var source = new LocalArchive();
            var downloader = new UpdateDownloader(source);
            var current = new Version(0, 1, 0);
            var components = new ComponentInstaller(downloader, desktop, current,
                [new UpdateComponent("keeppc.exe", paths.Cli)], paths.Update);
            var installer = new PackageInstaller(product, components, downloader, current);
            var candidate = new UpdateCandidate(manifest.Version, $"v{manifest.Version}", variant, archive, "", "");

            await installer.PrepareAsync(candidate, null, CancellationToken.None);

            var extraction = Path.GetDirectoryName(source.Target)!;
            await Assert.That(Path.GetDirectoryName(extraction)).IsEqualTo(paths.Update);
            await Assert.That(Directory.Exists(extraction)).IsFalse();
            await Assert.That(installer.ReadPending()).IsNotNull();
        }
        finally { root.Delete(true); }
    }

    private sealed class LocalArchive : IReleaseSource
    {
        public string? Target { get; private set; }

        public Task DownloadFileAsync(string url, string destinationPath, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            Target = destinationPath;
            File.Copy(url, destinationPath);
            return Task.CompletedTask;
        }

        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> DownloadTextAsync(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static void CopyBuild(string assembly, string target) =>
        File.Copy(Path.Combine(AppContext.BaseDirectory, assembly + ".dll"), target);
}
