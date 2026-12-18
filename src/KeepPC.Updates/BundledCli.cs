using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using KeepShell.Updates;

namespace KeepPC.Updates;

public static class BundledCli
{
    private const string LegacyMarker = "legacy-v1:";
    private const string PreferencesFile = "monitor.toml";
    private const string TransactionLock = "transaction.lock";
    private const string SessionLock = "session.lock";
    private static readonly byte[] BundleSignature =
        Convert.FromHexString("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae");

    public static InstallationPaths PrepareStartup(string desktop, Stream? embedded, string? profile = null)
    {
        var paths = new InstallationPaths(desktop, profile);
        var legacy = Path.Combine(paths.Root, ProductInstallation.CliAsset);
        if (!paths.Portable && embedded == null && IsLegacyPair(paths, legacy))
            Migrate(paths, legacy);

        paths = new InstallationPaths(desktop, profile);
        Ensure(paths, embedded);
        return paths;
    }

    public static void Ensure(InstallationPaths paths, Stream? embedded)
    {
        if (ProductInstallation.MatchesCli(paths.Desktop, paths.Cli))
        {
            RegisterOwner(paths);
            return;
        }
        if (embedded == null) return;
        if (!paths.Portable &&
            string.Equals(Path.GetFileName(paths.Desktop), ProductInstallation.DesktopFile, StringComparison.OrdinalIgnoreCase) &&
            ProductInstallation.MatchesCli(paths.Desktop, Path.Combine(paths.Root, ProductInstallation.CliAsset)) &&
            !File.Exists(paths.Cli) && !Directory.Exists(paths.Cli))
            return;
        if (File.Exists(paths.Cli) || Directory.Exists(paths.Cli))
            throw new IOException("В папке уже есть другой keeppc.exe.");

        InstallFile(paths.Cli, embedded, file => ProductInstallation.MatchesCli(paths.Desktop, file));
        if (!ProductInstallation.MatchesCli(paths.Desktop, paths.Cli))
            throw new IOException("Версия CLI не совпадает с версией KeepPC.");
        RegisterOwner(paths);
    }

    private static void RegisterOwner(InstallationPaths paths)
    {
        if (paths.Portable || File.Exists(paths.Owner)) return;
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(paths.Desktop));
        InstallFile(paths.Owner, content);
    }

    private static bool IsLegacyPair(InstallationPaths paths, string legacy) =>
        string.Equals(Path.GetFileName(paths.Desktop), ProductInstallation.DesktopFile, StringComparison.OrdinalIgnoreCase) &&
        ProductInstallation.MatchesCli(paths.Desktop, legacy) &&
        new ProductInstallation(paths.Desktop, legacy).SelfContained &&
        IsSingleFile(paths.Desktop) &&
        Directory.EnumerateFiles(paths.Root, "*.exe").Count(file => ProductInstallation.IsProduct(file, "KeepPC.Desktop")) == 1;

    private static bool IsSingleFile(string desktop)
    {
        using var stream = File.OpenRead(desktop);
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        try
        {
            var data = pe.GetSectionData(".data").GetContent().AsSpan();
            var index = data.IndexOf(BundleSignature);
            if (index < sizeof(long)) return false;
            var header = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(index - sizeof(long), sizeof(long)));
            return header > pe.PEHeaders.SectionHeaders.Max(section => (long)section.PointerToRawData + section.SizeOfRawData) &&
                header <= stream.Length - 12;
        }
        catch (BadImageFormatException) { return false; }
    }

    private static void Migrate(InstallationPaths paths, string legacy)
    {
        var marker = paths.Marker;
        var root = Path.Combine(paths.Root, "cli");
        var target = Path.Combine(root, ProductInstallation.CliAsset);
        if (!InstallationPaths.IsOrdinaryPath(marker) || !InstallationPaths.IsOrdinaryPath(target))
            throw new IOException("Путь установки KeepPC указывает на другой каталог.");

        var components = LegacyComponents(paths);
        using var transaction = OpenLegacyLock(components, TransactionLock);
        using var session = OpenLegacyLock(components, SessionLock);
        using var source = File.OpenRead(legacy);
        var hash = Convert.ToHexString(SHA256.HashData(source));
        source.Position = 0;
        InstallFile(target, source, file => ProductInstallation.MatchesCli(paths.Desktop, file));
        if (!HasHash(target, hash))
            throw new IOException("В папке уже есть другой keeppc.exe.");

        var preferences = Path.Combine(paths.Data, PreferencesFile);
        if (InstallationPaths.IsPlainFile(preferences))
        {
            using var settings = File.OpenRead(preferences);
            InstallFile(Path.Combine(paths.Root, "data", PreferencesFile), settings);
        }
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(LegacyMarker + hash));
        InstallFile(marker, content);
    }

    public static void FinalizeLegacyMigration(InstallationPaths paths)
    {
        if (!paths.Portable || !ProductInstallation.MatchesCli(paths.Desktop, paths.Cli) ||
            !InstallationPaths.IsPlainFile(paths.Marker) ||
            new FileInfo(paths.Marker).Length != LegacyMarker.Length + 64)
            return;

        var marker = File.ReadAllText(paths.Marker);
        if (!marker.StartsWith(LegacyMarker, StringComparison.Ordinal)) return;
        var legacy = Path.Combine(paths.Root, ProductInstallation.CliAsset);
        var components = LegacyComponents(paths);
        var update = Path.GetDirectoryName(components)!;
        var transactionPath = Path.Combine(components, TransactionLock);
        var sessionPath = Path.Combine(components, SessionLock);
        if (!File.Exists(legacy) && !File.Exists(transactionPath) && !File.Exists(sessionPath) ||
            !CanCleanLegacyUpdate(update, components))
            return;

        using var transaction = OpenLegacyLock(components, TransactionLock);
        using var session = OpenLegacyLock(components, SessionLock);
        if (transaction.Length != 0 || session.Length != 0 || !CanCleanLegacyUpdate(update, components))
            return;

        if (InstallationPaths.IsPlainFile(legacy))
        {
            using var source = File.Open(legacy, FileMode.Open, FileAccess.Read, FileShare.Delete);
            if (Convert.ToHexString(SHA256.HashData(source)) != marker[LegacyMarker.Length..]) return;
            File.Delete(legacy);
        }
        File.Delete(sessionPath);
        File.Delete(transactionPath);
    }

    private static bool CanCleanLegacyUpdate(string update, string components) =>
        InstallationPaths.IsOrdinaryPath(components) &&
        (!Directory.Exists(update) || Directory.EnumerateFileSystemEntries(update)
            .All(path => string.Equals(path, components, StringComparison.OrdinalIgnoreCase))) &&
        (!Directory.Exists(components) || Directory.EnumerateFileSystemEntries(components)
            .All(path => Path.GetFileName(path) is TransactionLock or SessionLock && InstallationPaths.IsPlainFile(path)));

    private static string LegacyComponents(InstallationPaths paths) =>
        Path.Combine(UpdateEnvironment.GetStagingDirectory(paths.Desktop), "components");

    private static FileStream OpenLegacyLock(string components, string name)
    {
        var path = Path.Combine(components, name);
        if (!InstallationPaths.IsOrdinaryPath(path))
            throw new IOException("Путь обновления KeepPC указывает на другой каталог.");
        Directory.CreateDirectory(components);
        return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Delete);
    }

    private static bool HasHash(string path, string hash)
    {
        if (!InstallationPaths.IsPlainFile(path)) return false;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)) == hash;
    }

    private static void InstallFile(string target, Stream source, Func<string, bool>? validate = null)
    {
        if (!InstallationPaths.IsOrdinaryPath(target))
            throw new IOException("Путь установки KeepPC указывает на другой каталог.");
        if (File.Exists(target)) return;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(target)!).FullName;
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try { source.CopyTo(file); }
            catch
            {
                file.Dispose();
                File.Delete(temp);
                throw;
            }
        }
        try
        {
            if (validate != null && !validate(temp))
                throw new IOException("Версия CLI не совпадает с версией KeepPC.");
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target)) { }
        }
        finally { File.Delete(temp); }
    }
}
