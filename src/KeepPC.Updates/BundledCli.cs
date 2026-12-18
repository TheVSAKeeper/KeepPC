namespace KeepPC.Updates;

public static class BundledCli
{
    public static void Ensure(InstallationPaths paths, Stream? embedded)
    {
        if (paths.Portable && File.Exists(paths.Cli)) return;
        var root = Path.GetDirectoryName(paths.Desktop)!;
        var legacy = Path.Combine(root, ProductInstallation.CliAsset);
        if (string.Equals(legacy, paths.Desktop, StringComparison.OrdinalIgnoreCase)) legacy = "";
        var migrate = ProductInstallation.IsProduct(legacy, "keeppc") &&
            ProductInstallation.VersionOf(legacy) == ProductInstallation.VersionOf(paths.Desktop);
        if (embedded == null && !migrate) return;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(paths.Cli)!).FullName;
        if (!Matches(paths.Desktop, paths.Cli))
        {
            using var source = embedded == null ? File.OpenRead(legacy) : null;
            var temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    (embedded ?? source!).CopyTo(file);
                if (!ProductInstallation.IsProduct(temp, "keeppc") ||
                    ProductInstallation.VersionOf(temp) != ProductInstallation.VersionOf(paths.Desktop))
                    throw new IOException("Версия CLI не совпадает с версией KeepPC.");
                try { File.Move(temp, paths.Cli); }
                catch (IOException) when (Matches(paths.Desktop, paths.Cli)) { }
            }
            finally { File.Delete(temp); }
        }
        if (!paths.Portable && !File.Exists(paths.Owner))
        {
            using var output = new StreamWriter(new FileStream(paths.Owner, FileMode.CreateNew, FileAccess.Write, FileShare.None));
            output.Write(paths.Desktop);
        }
        if (!migrate || (!paths.Portable && !string.Equals(File.ReadAllText(paths.Owner), paths.Desktop, StringComparison.OrdinalIgnoreCase)) ||
            Directory.EnumerateFiles(root, "KeepPC*.exe").Count(f => ProductInstallation.IsProduct(f, "KeepPC.Desktop")) != 1)
            return;
        using var old = File.Open(legacy, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var installed = File.OpenRead(paths.Cli);
        if (System.Security.Cryptography.SHA256.HashData(old).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(installed)))
            File.Delete(legacy);
    }

    private static bool Matches(string desktop, string target)
    {
        if (!File.Exists(target)) return false;
        if (!ProductInstallation.IsProduct(target, "keeppc") ||
            ProductInstallation.VersionOf(target) != ProductInstallation.VersionOf(desktop))
            throw new IOException("В папке уже есть другой keeppc.exe.");
        return true;
    }
}
