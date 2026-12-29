using System.Text;

namespace KeepPC.Benchmarks.Probes;

internal sealed class ProbeBuild : IDisposable
{
    private readonly FileStream _lease;
    internal string Folder { get; }

    internal ProbeBuild() : this(Path.Combine(Environment.CurrentDirectory, "bin", "probe-work")) { }

    internal ProbeBuild(string root)
    {
        var parent = new DirectoryInfo(root);
        if (HasLink(parent)) throw new IOException($"Папка для сборки содержит ссылку: {root}");
        parent.Create();
        foreach (var entry in parent.EnumerateDirectories())
        {
            try { Recover(entry); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (ex.HResult != unchecked((int)0x80070020)) Console.Error.WriteLine(ex.Message);
            }
        }

        string id = Guid.NewGuid().ToString("N");
        var entryFolder = parent.CreateSubdirectory(id);
        Folder = Path.Combine(entryFolder.FullName, "build");
        _lease = new FileStream(Path.Combine(entryFolder.FullName, ".owner"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.Inheritable | FileShare.Delete);
        try
        {
            _lease.Write(Signature(id));
            _lease.Flush();
            Directory.CreateDirectory(Folder);
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    private static byte[] Signature(string id) => Encoding.UTF8.GetBytes("KeepPC.ProbeBuild/" + id);

    private static bool HasLink(DirectoryInfo? directory)
    {
        for (; directory != null; directory = directory.Parent)
            if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        return false;
    }

    private static void Recover(DirectoryInfo entry)
    {
        string id = entry.Name;
        if (!Guid.TryParseExact(id, "N", out _) || HasLink(entry)) return;
        var marker = new FileInfo(Path.Combine(entry.FullName, ".owner"));
        if (!marker.Exists || marker.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        using (var lease = marker.Open(FileMode.Open, FileAccess.Read, FileShare.None))
        {
            byte[] expected = Signature(id);
            if (lease.Length != expected.Length) return;
            var actual = new byte[expected.Length];
            lease.ReadExactly(actual);
            if (!actual.AsSpan().SequenceEqual(expected)) return;
            Remove(Path.Combine(entry.FullName, "build"));
        }
        marker.Delete();
        entry.Delete();
    }

    private static void Remove(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists) return;
        if (HasLink(folder) || ContainsLink(folder))
            throw new IOException($"Пропущена папка сборки со ссылкой: {path}");
        folder.Delete(recursive: true);
    }

    private static bool ContainsLink(DirectoryInfo folder) =>
        folder.EnumerateFileSystemInfos().Any(entry => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            entry is DirectoryInfo child && ContainsLink(child));

    public void Dispose()
    {
        if (!_lease.CanRead) return;
        try { Remove(Folder); }
        finally { _lease.Dispose(); }
        File.Delete(_lease.Name);
        Directory.Delete(Path.GetDirectoryName(Folder)!);
    }
}
