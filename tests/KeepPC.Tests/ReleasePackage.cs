using System.IO.Compression;
using KeepShell.Updates;

namespace KeepPC.Tests;

internal sealed record ReleasePackage(string Folder, Version Version, UpdateVariant Variant)
{
    internal static string ReleaseDirectory
    {
        get
        {
            string? path = Environment.GetEnvironmentVariable("KEEPPC_RELEASE_DIR");
            if (string.IsNullOrEmpty(path)) Skip.Test("Requires a packaged release.");
            return Path.GetFullPath(path!);
        }
    }

    internal static async Task<ReleasePackage> LoadAsync(bool portable = true)
    {
        string path = ReleaseDirectory;
        string json = await File.ReadAllTextAsync(Path.Combine(path, "update-manifest.json"));
        var manifest = ReleaseManifest.Parse(json) ?? throw new InvalidDataException("Invalid release manifest.");
        var variant = manifest.Select(UpdateKind.Directory, "x64", portable, 11)
            ?? throw new InvalidDataException("Missing release archive.");
        return new(path, manifest.Version, variant);
    }

    private string Archive => Path.Combine(Folder, Variant.AssetName);
    internal UpdateCandidate Candidate => new(Version, $"v{Version}", Variant, Archive, "", "");
    internal Task ExtractAsync(DirectoryInfo destination) => ZipFile.ExtractToDirectoryAsync(Archive, destination.FullName);
}
