using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KeepPC.Monitor;

public sealed class HistoryArchive(string directory, TimeProvider? clock = null)
{
    private const int RecordSize = 160;
    private static ReadOnlySpan<byte> Signature => "KeepPC01"u8;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
    private string? _warning;
    public string? Warning => Volatile.Read(ref _warning);

    internal ArchiveWriter Start(Guid session, TimeSpan? retention = null) => new(this, session, retention);

    internal void Warn(Exception error)
    {
        Trace.TraceError("Ошибка архива замеров: {0}", error);
        Volatile.Write(ref _warning, "В архиве есть пропуски. Проверьте свободное место и доступ к папке данных.");
    }

    internal DateOnly Day(DateTimeOffset utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, _clock.LocalTimeZone).DateTime);

    private string FileName(DateOnly day, string extension) =>
        Path.Combine(directory, day.ToString("'history-'yyyy-MM-dd", CultureInfo.InvariantCulture) + extension);

    private static void CheckPath(string path)
    {
        for (string? item = Path.GetFullPath(path); item != null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if (File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Путь к архиву содержит перенаправление.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private FileStream Open(DateOnly day, string extension, bool write)
    {
        string path = FileName(day, extension);
        CheckPath(path);
        var stream = write
            ? new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            if (write && stream.Length == 0) stream.Write(Signature);
            else
            {
                Span<byte> header = stackalloc byte[8];
                stream.ReadExactly(header);
                if (!Signature.SequenceEqual(header)) throw new InvalidDataException("Неизвестный формат архива.");
            }
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal FileStream LockWriter()
    {
        var path = Path.Combine(directory, "writer.lock");
        CheckPath(path);
        Directory.CreateDirectory(directory);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private IEnumerable<DateOnly> Days()
    {
        CheckPath(directory);
        if (!Directory.Exists(directory)) yield break;
        foreach (var file in Directory.EnumerateFiles(directory, "history-????-??-??.kpi"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DateOnly.TryParseExact(name.AsSpan(8), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                yield return day;
        }
    }

    internal void Expire()
    {
        var first = Today.AddDays(-29);
        foreach (var day in Days())
        {
            if (day >= first) continue;
            foreach (var extension in new[] { ".kpa", ".kpi" })
            {
                var file = FileName(day, extension);
                if (!File.Exists(file)) continue;
                using (Open(day, extension, write: false)) { }
                File.Delete(file);
            }
        }
    }

    internal void Save(Guid session, List<ArchiveEntry> entries)
    {
        var samples = entries.Select(e => ArchiveSample.From(session, e)).ToArray();
        var day = Day(samples[0].CapturedAtUtc);
        using var buffer = new MemoryStream();
        buffer.Position = sizeof(int);
        using (var machine = new ZstandardStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            JsonSerializer.Serialize(machine, samples, ArchiveJsonContext.Default.ArchiveSampleArray);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.GetBuffer(), checked((int)buffer.Position));
        using (var compressed = new ZstandardStream(buffer, new ZstandardCompressionOptions { Quality = 3 }, leaveOpen: true))
        using (var processes = new BufferedStream(compressed))
            ArchiveProcesses.Write(processes, entries);
        var bytes = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
        using var index = Open(day, ".kpi", write: true);
        using var data = Open(day, ".kpa", write: true);
        var offset = data.Seek(0, SeekOrigin.End);
        data.Write(bytes);
        data.Flush(flushToDisk: true);

        using var record = new MemoryStream(RecordSize);
        using var writer = new BinaryWriter(record, Encoding.UTF8, leaveOpen: true);
        writer.Write(session.ToByteArray());
        writer.Write(samples[0].Sequence);
        writer.Write(samples.Length);
        writer.Write(samples[0].CapturedAtUtc.UtcTicks);
        writer.Write(samples[^1].CapturedAtUtc.UtcTicks);
        writer.Write(samples.Max(s => s.Cpu.ProcessorTimePct) ?? double.NaN);
        writer.Write(samples.Max(s => s.Memory.UsedGb));
        writer.Write(samples.Max(s => s.DiskMbPerSec) ?? double.NaN);
        writer.Write(samples.Max(s => s.Devices.ExternalNetwork.TotalBps) ?? double.NaN);
        writer.Write(samples.Max(s => s.GpuPct) ?? double.NaN);
        writer.Write(offset);
        writer.Write(bytes.Length);
        writer.Write(SHA256.HashData(bytes));
        writer.Write(SHA256.HashData(record.GetBuffer().AsSpan(0, RecordSize - SHA256.HashSizeInBytes)));
        Debug.Assert(record.Length == RecordSize);
        // Only a complete index record publishes the block. Replace a torn final record after a crash.
        index.Position = index.Length - (index.Length - Signature.Length) % RecordSize;
        index.Write(record.GetBuffer(), 0, RecordSize);
        index.Flush(flushToDisk: true);
    }

    private static ArchiveMinute Parse(DateOnly day, byte[] block)
    {
        using var memory = new MemoryStream(block, writable: false);
        using var reader = new BinaryReader(memory);
        double? Value()
        {
            double value = reader.ReadDouble();
            return double.IsNaN(value) ? null : value;
        }
        var result = new ArchiveMinute(day, new Guid(reader.ReadBytes(16)), reader.ReadInt64(), reader.ReadInt32(),
            new(reader.ReadInt64(), TimeSpan.Zero), new(reader.ReadInt64(), TimeSpan.Zero), Value(), Value(), Value(), Value(), Value())
        {
            Offset = reader.ReadInt64(),
            Length = reader.ReadInt32(),
            Digest = reader.ReadBytes(SHA256.HashSizeInBytes)
        };
        if (result.SessionId == Guid.Empty || result.Count <= 0 || result.FirstSequence <= 0 ||
            result.Offset < Signature.Length || result.Length <= sizeof(int) || result.FirstSequence > long.MaxValue - result.Count)
            throw new InvalidDataException();
        return result;
    }

    public DateOnly[] AvailableDays()
    {
        var today = Today;
        return Days().Where(d => d >= today.AddDays(-29) && d <= today).OrderDescending().ToArray();
    }

    public ArchiveMinute[] List(DateOnly? date = null, CancellationToken token = default)
    {
        var result = new List<ArchiveMinute>();
        var block = new byte[RecordSize];
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        foreach (var day in AvailableDays())
        {
            if (date.HasValue && day != date) continue;
            using var index = Open(day, ".kpi", write: false);
            var end = index.Length;
            while (end - index.Position >= RecordSize)
            {
                token.ThrowIfCancellationRequested();
                index.ReadExactly(block);
                SHA256.HashData(block.AsSpan(0, RecordSize - hash.Length), hash);
                if (!hash.SequenceEqual(block.AsSpan(RecordSize - hash.Length)))
                {
                    Warn(new InvalidDataException("Повреждён индекс архива."));
                    continue;
                }
                result.Add(Parse(day, block));
            }
        }
        return result.ToArray();
    }

    public ArchiveSample[] Read(ArchiveMinute minute)
    {
        if (minute.Day < Today.AddDays(-29) || minute.Day > Today) throw SampleId.Unavailable();
        using var file = Open(minute.Day, ".kpa", write: false);
        if (minute.Offset < Signature.Length || minute.Length <= sizeof(int) || minute.Length > file.Length - minute.Offset)
            throw new InvalidDataException("В архиве нет полного блока данных.");
        file.Position = minute.Offset;
        var bytes = new byte[minute.Length];
        file.ReadExactly(bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(minute.Digest))
            throw new InvalidDataException("Повреждён блок архива.");
        int split = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (split <= sizeof(int) || split >= bytes.Length) throw new InvalidDataException();
        using var systemBytes = new MemoryStream(bytes, sizeof(int), split - sizeof(int));
        using var machine = new ZstandardStream(systemBytes, CompressionMode.Decompress);
        var samples = JsonSerializer.Deserialize(machine, ArchiveJsonContext.Default.ArchiveSampleArray)
            ?? throw new InvalidDataException();
        if (samples.Length != minute.Count) throw new InvalidDataException();
        for (int i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            if (sample == null || sample.SessionId != minute.SessionId || sample.Sequence != minute.FirstSequence + i ||
                sample.ProcessCount < 0 || sample.Cpu == null || sample.Memory == null || sample.PhysicalDisks == null ||
                sample.Devices?.Network == null || sample.Devices.Graphics == null) throw new InvalidDataException();
        }
        using var processBytes = new MemoryStream(bytes, split, bytes.Length - split);
        using var compressed = new ZstandardStream(processBytes, CompressionMode.Decompress);
        using var processes = new BufferedStream(compressed);
        ArchiveProcesses.Read(processes, samples);
        return samples;
    }

    public ArchiveSample[] ReadMinute(string key)
    {
        var id = SampleId.Parse(key);
        var minute = List().FirstOrDefault(m => m.SessionId == id.Session && id.Sequence >= m.FirstSequence &&
            id.Sequence - m.FirstSequence < m.Count) ?? throw SampleId.Unavailable();
        return Read(minute);
    }

    public ArchiveSample Find(string key) => ReadMinute(key).Single(s => s.Key == key);
}
