using System.Diagnostics;
using KeepShell.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace KeepPC.Updates;

public sealed record ProductInstallation(string? Desktop, string? Cli)
{
    public const string Repository = "TheVSAKeeper/KeepPC";
    public const string CliAsset = "keeppc.exe";
    private const string DesktopFile = "KeepPC.Desktop.exe";

    public static ProductInstallation FromDesktop(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var cli = Path.Combine(folder, CliAsset);
        if (!File.Exists(cli) && IsSubfolder(folder))
            cli = Path.GetFullPath(Path.Combine(folder, "..", CliAsset));
        return new(path, IsProduct(cli, "keeppc") ? cli : null);
    }

    private static bool IsSubfolder(string folder) =>
        string.Equals(Path.GetFileName(folder), "desktop", StringComparison.OrdinalIgnoreCase);

    public static ProductInstallation FromCli(string path)
    {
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

    private static bool IsProduct(string path, string name) =>
        File.Exists(path) && string.Equals(FileVersionInfo.GetVersionInfo(path).ProductName, name, StringComparison.OrdinalIgnoreCase);

    public static Version? VersionOf(string? path)
    {
        if (path == null) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    public static UpdateOptions Options(bool desktop = true, bool cli = true) => new()
    {
        RepositorySlug = Repository,
        UserAgent = "KeepPC",
        Check = new()
        {
            ExactAssetName = desktop ? null : CliAsset,
            CompanionAssets = desktop && cli ? [CliAsset] : [],
            AssetNaming = new() { ProductPrefix = "KeepPC-v", IncludeArchitecture = true, Extensions = [".exe"] },
            ChecksumsAssetName = "SHA256SUMS.txt"
        }
    };

    public void Register(IServiceCollection services, IUpdateEnvironment environment)
    {
        var options = Options(Desktop != null, Cli != null);
        services.AddKeepShellUpdates(environment, options);
        services.AddSingleton(provider => new ComponentInstaller(provider.GetRequiredService<UpdateDownloader>(),
            Desktop ?? Cli!, environment.CurrentVersion,
            Desktop != null && Cli != null ? [new UpdateComponent(CliAsset, Cli)] : []));
        services.AddSingleton<IUpdateInstaller>(provider => provider.GetRequiredService<ComponentInstaller>());
    }
}
