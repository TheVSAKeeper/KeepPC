using System.IO.Compression;
using System.Security.Cryptography;
using KeepShell.Updates;

namespace KeepPC.Updates;

// KeepShell owns the transaction, locks and rollback. Only the download comes from a two-file ZIP.
public sealed class PackageInstaller(ProductInstallation installation, ComponentInstaller components,
    UpdateDownloader downloader, Version current) : IUpdateInstaller
{
    public PendingUpdate? ReadPending() => components.ReadPending();
    public bool DiscardPending(Version version) => components.DiscardPending(version);

    public async Task<PendingUpdate> PrepareAsync(UpdateCandidate candidate, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        if (candidate.Variant.Kind != UpdateKind.Directory || !candidate.Variant.AssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            candidate.Variant.SelfContained != installation.SelfContained)
            throw new UpdateException("Нужен ZIP для установленной редакции KeepPC.");

        var paths = new InstallationPaths(installation.Desktop!);
        var folder = paths.Portable ? CreatePortableExtractionFolder(paths) : Directory.CreateTempSubdirectory("keeppc-update-");
        try
        {
            var zip = await downloader.DownloadVerifiedAsync(candidate, folder.FullName, progress, cancellationToken)
                .ConfigureAwait(false);
            await using var archive = await ZipFile.OpenReadAsync(zip, cancellationToken).ConfigureAwait(false);
            if (archive.Entries.Count != 2 || archive.GetEntry(ProductInstallation.DesktopFile) == null ||
                archive.GetEntry(ProductInstallation.CliAsset) == null)
                throw new UpdateException("В архиве ожидаются KeepPC.Desktop.exe и keeppc.exe.");

            async Task<UpdateCandidate> ExtractAsync(string name)
            {
                var entry = archive.GetEntry(name)!;
                var path = Path.Combine(folder.FullName, name);
                await using var input = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                output.Position = 0;
                var hash = await SHA256.HashDataAsync(output, cancellationToken).ConfigureAwait(false);
                var variant = candidate.Variant with { AssetName = name, Sha256 = Convert.ToHexString(hash), Size = output.Length };
                return candidate with { Variant = variant, DownloadUrl = name, Companions = [] };
            }

            var desktop = await ExtractAsync(ProductInstallation.DesktopFile).ConfigureAwait(false);
            var cli = await ExtractAsync(ProductInstallation.CliAsset).ConfigureAwait(false);
            var desktopPath = Path.Combine(folder.FullName, ProductInstallation.DesktopFile);
            var cliPath = Path.Combine(folder.FullName, ProductInstallation.CliAsset);
            if (!ProductInstallation.MatchesCli(desktopPath, cliPath) ||
                new ProductInstallation(desktopPath, cliPath).SelfContained != installation.SelfContained ||
                UpdateVersioning.Normalize(ProductInstallation.VersionOf(desktopPath)!) != UpdateVersioning.Normalize(candidate.Version))
                throw new UpdateException("Версия или редакция файлов в архиве не совпадает с выпуском.");

            if (installation.Cli != null) desktop = desktop with { Companions = [cli] };
            var local = new UpdateDownloader(new ExtractedFiles(folder.FullName));
            return await installation.Components(local, current).PrepareAsync(desktop, null, cancellationToken)
                .ConfigureAwait(false);
        }
        finally { folder.Delete(true); }
    }

    private static DirectoryInfo CreatePortableExtractionFolder(InstallationPaths paths)
    {
        if (!InstallationPaths.IsOrdinaryPath(paths.Update))
            throw new UpdateException("Папка обновления KeepPC указывает на другой каталог.");
        return Directory.CreateDirectory(Path.Combine(paths.Update, $"extract-{Guid.NewGuid():N}"));
    }

    private sealed class ExtractedFiles(string folder) : IReleaseSource
    {
        public Task DownloadFileAsync(string url, string destinationPath, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (url is not (ProductInstallation.DesktopFile or ProductInstallation.CliAsset))
                throw new UpdateException("Неизвестный компонент KeepPC.");
            File.Copy(Path.Combine(folder, url), destinationPath, true);
            return Task.CompletedTask;
        }

        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> DownloadTextAsync(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
