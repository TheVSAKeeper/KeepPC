using System.Diagnostics;
using KeepShell.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace KeepPC.Updates;

public sealed record ProductInstallation(string? Desktop, string? Cli)
{
    public const string Repository = "TheVSAKeeper/KeepPC";
    public const string CliAsset = "keeppc.exe";
    internal const string DesktopFile = "KeepPC.Desktop.exe";

    // The NativeAOT CLI reads the desktop version resource even after the EXE is renamed.
    public bool SelfContained => Desktop == null ||
        FileVersionInfo.GetVersionInfo(Desktop).FileDescription != "KeepPC Desktop (.NET 11)";

    public static ProductInstallation FromDesktop(string path)
    {
        var layout = new InstallationPaths(path);
        if (MatchesCli(path, layout.Cli)) return new(path, layout.Cli);
        if (layout.Portable || File.Exists(layout.Cli) || Directory.Exists(layout.Cli) ||
            string.Equals(Path.GetFileName(path), CliAsset, StringComparison.OrdinalIgnoreCase))
            return new(path, null);
        var folder = Path.GetDirectoryName(path)!;
        var cli = Path.Combine(folder, CliAsset);
        if (!File.Exists(cli) && IsSubfolder(folder))
            cli = Path.GetFullPath(Path.Combine(folder, "..", CliAsset));
        return new(path, MatchesCli(path, cli) ? cli : null);
    }

    private static bool IsSubfolder(string folder) =>
        string.Equals(Path.GetFileName(folder), "desktop", StringComparison.OrdinalIgnoreCase);

    public static ProductInstallation FromCli(string path)
    {
        path = Path.GetFullPath(path);
        if (InstallationPaths.FindOwner(path) is { } owner && IsProduct(owner, "KeepPC.Desktop") &&
            string.Equals(FromDesktop(owner).Cli, path, StringComparison.OrdinalIgnoreCase))
            return new(owner, path);
        var folder = Path.GetDirectoryName(path)!;
        var candidates = Directory.EnumerateFiles(folder, "KeepPC*.exe")
            .Append(Path.Combine(folder, "desktop", DesktopFile))
            .Where(file => IsProduct(file, "KeepPC.Desktop"))
            .Where(file => string.Equals(FromDesktop(file).Cli, path, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (candidates.Length > 1)
            throw new InvalidOperationException("В папке несколько версий окна KeepPC. Оставьте одну версию рядом с CLI.");
        return new(candidates.SingleOrDefault(), path);
    }

    internal static bool IsProduct(string path, string name) =>
        InstallationPaths.IsPlainFile(path) &&
        string.Equals(FileVersionInfo.GetVersionInfo(path).ProductName, name, StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesCli(string desktop, string cli) =>
        IsProduct(cli, "keeppc") && IsProduct(desktop, "KeepPC.Desktop") && VersionOf(cli) == VersionOf(desktop);

    public static Version? VersionOf(string? path)
    {
        if (path == null) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    private static readonly UpdateMirror ReleaseMirror = CreateMirror();

    private static UpdateMirror CreateMirror()
    {
        using var key = typeof(ProductInstallation).Assembly.GetManifestResourceStream("KeepPC.PublisherPublicKey")
            ?? throw new InvalidOperationException("Не найден открытый ключ издателя KeepPC.");
        using var reader = new StreamReader(key);
        return new UpdateMirror(new Uri("https://updates.keep2space.ru/keeppc/"), reader.ReadToEnd());
    }

    public static UpdateOptions Options(bool desktop = true) => new()
    {
        RepositorySlug = Repository,
        Mirror = ReleaseMirror,
        UserAgent = "KeepPC",
        AllowFrameworkDependentUpdate = true,
        Check = new()
        {
            ExactAssetName = desktop ? null : CliAsset,
            ChecksumsAssetName = "SHA256SUMS.txt"
        }
    };

    public void Register(IServiceCollection services, IUpdateEnvironment environment)
    {
        var options = Options(Desktop != null);
        services.AddKeepShellUpdates(environment, options);
        services.AddSingleton(provider => Components(provider.GetRequiredService<UpdateDownloader>(), environment.CurrentVersion));
        services.AddSingleton<IUpdateInstaller>(provider =>
        {
            var components = provider.GetRequiredService<ComponentInstaller>();
            return Desktop == null ? components : new PackageInstaller(this, components,
                provider.GetRequiredService<UpdateDownloader>(), environment.CurrentVersion);
        });
    }

    internal ComponentInstaller Components(UpdateDownloader downloader, Version current) =>
        new(downloader, Desktop ?? Cli!, current,
            Desktop != null && Cli != null ? [new UpdateComponent(CliAsset, Cli)] : [],
            Desktop != null ? new InstallationPaths(Desktop).Update : UpdateEnvironment.GetStagingDirectory(Cli!));
}
