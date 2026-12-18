using System.Security.Cryptography;
using System.Text;

namespace KeepPC.Updates;

public sealed class InstallationPaths
{
    public string Desktop { get; }
    public bool Portable { get; }
    public string Data { get; }
    public string Cli { get; }
    public string Update { get; }
    internal string Owner => Path.Combine(Path.GetDirectoryName(Cli)!, "desktop.path");

    public InstallationPaths(string desktop, string? profile = null)
    {
        Desktop = Path.GetFullPath(desktop);
        var root = Path.GetDirectoryName(Desktop)!;
        Portable = File.Exists(Path.Combine(root, "portable"));
        Data = Portable ? Path.Combine(root, "data") : profile ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeepPC");
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Desktop.ToUpperInvariant())));
        Cli = Path.Combine(Portable ? Path.Combine(root, "cli") : Path.Combine(Data, "cli", id), ProductInstallation.CliAsset);
        Update = Portable ? Path.Combine(Data, "update") : Path.Combine(Data, "update", id);
    }

    internal static string? FindOwner(string cli)
    {
        var folder = Path.GetDirectoryName(cli)!;
        var parent = Path.GetDirectoryName(folder);
        if (parent == null) return null;
        if (string.Equals(Path.GetFileName(folder), "cli", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(parent, "portable")))
            return Path.Combine(parent, "KeepPC.exe");

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeepPC", "cli");
        if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)) return null;
        var file = Path.Combine(folder, "desktop.path");
        if (!File.Exists(file)) return null;
        var path = File.ReadAllText(file);
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return string.Equals(new InstallationPaths(path).Cli, cli, StringComparison.OrdinalIgnoreCase) ? path : null;
    }
}
