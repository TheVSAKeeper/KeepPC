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
    internal string Root => Path.GetDirectoryName(Desktop)!;
    internal string Marker => Path.Combine(Root, "portable");
    internal string Owner => Path.Combine(Path.GetDirectoryName(Cli)!, "desktop.path");

    public InstallationPaths(string desktop, string? profile = null)
    {
        Desktop = Path.GetFullPath(desktop);
        Portable = IsPlainFile(Marker);
        Data = Portable ? Path.Combine(Root, "data") : profile ?? Profile;
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Desktop.ToUpperInvariant())));
        Cli = Path.Combine(Portable ? Path.Combine(Root, "cli") : Path.Combine(Data, "cli", id), ProductInstallation.CliAsset);
        Update = Portable ? Path.Combine(Data, "update") : Path.Combine(Data, "update", id);
    }

    internal static string Profile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeepPC");

    internal static bool IsPlainFile(string path) => File.Exists(path) && IsOrdinaryPath(path);

    internal static bool IsOrdinaryPath(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return true;
    }

    internal static string? FindOwner(string cli)
    {
        var folder = Path.GetDirectoryName(cli)!;
        var parent = Path.GetDirectoryName(folder);
        if (parent == null) return null;
        if (string.Equals(Path.GetFileName(folder), "cli", StringComparison.OrdinalIgnoreCase) &&
            IsPlainFile(Path.Combine(parent, "portable")))
        {
            var owners = new[] { "KeepPC.exe", ProductInstallation.DesktopFile }
                .Select(name => Path.Combine(parent, name))
                .Where(path => ProductInstallation.IsProduct(path, "KeepPC.Desktop")).ToArray();
            return owners.Length == 1 ? owners[0] : null;
        }

        var root = Path.Combine(Profile, "cli");
        if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)) return null;
        var file = Path.Combine(folder, "desktop.path");
        if (!IsPlainFile(file)) return null;
        var path = File.ReadAllText(file);
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return string.Equals(new InstallationPaths(path).Cli, cli, StringComparison.OrdinalIgnoreCase) ? path : null;
    }
}
