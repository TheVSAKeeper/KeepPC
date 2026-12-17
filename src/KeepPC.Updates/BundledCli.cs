namespace KeepPC.Updates;

public static class BundledCli
{
    public static void Install(string desktop, Stream content)
    {
        var directory = Path.GetDirectoryName(desktop)!;
        var target = Path.Combine(directory, ProductInstallation.CliAsset);
        if (Matches(desktop, target)) return;
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file) content.CopyTo(file);
            try { File.Move(temporary, target); }
            catch (IOException) when (Matches(desktop, target)) { }
        }
        finally { File.Delete(temporary); }
    }

    private static bool Matches(string desktop, string target)
    {
        if (!File.Exists(target)) return false;
        if (ProductInstallation.FromDesktop(desktop).Cli == null ||
            ProductInstallation.VersionOf(target) != ProductInstallation.VersionOf(desktop))
            throw new IOException("В папке уже есть другой keeppc.exe.");
        return true;
    }
}
