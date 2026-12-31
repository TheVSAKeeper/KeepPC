using System.Globalization;
using System.Text.Json;

namespace KeepPC.Monitor;

internal sealed class UsageStore(string directory) : IDisposable
{
    private FileStream? _writer;

    internal void Open()
    {
        for (var folder = new DirectoryInfo(directory); folder != null; folder = folder.Parent)
            if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Каталог статистики содержит перенаправление.");
        Directory.CreateDirectory(directory);
        var writer = Path.Combine(directory, "writer.lock");
        if (File.Exists(writer) && File.GetAttributes(writer).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Файл блокировки содержит перенаправление.");
        _writer ??= new FileStream(writer, FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }

    private IEnumerable<(DateOnly Date, string Path)> Files()
    {
        foreach (var file in Directory.EnumerateFiles(directory, "usage-*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DateOnly.TryParseExact(name.AsSpan(6), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                yield return (date, file);
        }
    }

    internal void Restore(Dictionary<DateOnly, UsageDay> days)
    {
        foreach (var (date, file) in Files())
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            using var input = File.OpenRead(file);
            var day = JsonSerializer.Deserialize(input, HistoryJsonContext.Default.UsageDay);
            if (day?.Apps == null || day.From > day.Until || day.Observed <= 0 ||
                day.KnownFocus < 0 || day.KnownFocus > day.Observed)
                throw new InvalidDataException("Неверные дневные итоги использования приложений.");
            foreach (var (key, app) in day.Apps)
                if (key.Length == 0 || string.IsNullOrEmpty(app.Name) || app.Total < 0 ||
                    app.Total > day.Observed || app.Foreground < 0 || app.Background < 0 ||
                    app.Foreground > app.Total - app.Background || app.Launches < 0)
                    throw new InvalidDataException("Неверные длительности работы приложения.");
            days[date] = day;
        }
    }

    internal void Write(DateOnly date, UsageDay day)
    {
        string path = Path.Combine(directory, date.ToString("'usage-'yyyy-MM-dd'.json'", CultureInfo.InvariantCulture));
        string temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, day, HistoryJsonContext.Default.UsageDay);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    internal void RemovePending()
    {
        foreach (var path in Directory.EnumerateFiles(directory, "usage-????-??-??.json.tmp"))
            if (DateOnly.TryParseExact(Path.GetFileName(path).AsSpan(6, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _)) File.Delete(path);
    }

    internal void Clear()
    {
        if (_writer == null) throw new IOException("Нет доступа к файлам статистики.");
        RemovePending();
        foreach (var (_, file) in Files()) File.Delete(file);
    }

    public void Dispose() => _writer?.Dispose();
}
