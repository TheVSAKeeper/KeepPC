using System.Threading.Channels;

namespace KeepPC.Monitor;

internal sealed class ArchiveWriter : IAsyncDisposable
{
    private readonly HistoryArchive _archive;
    private readonly Guid _session;
    private readonly TimeSpan? _retention;
    private readonly Channel<List<ArchiveEntry>> _queue = Channel.CreateUnbounded<List<ArchiveEntry>>();
    private readonly Lock _dequeue = new();
    private readonly Task _saving;
    private List<ArchiveEntry> _pending = [];
    private DateOnly? _cleaned;

    internal ArchiveWriter(HistoryArchive archive, Guid session, TimeSpan? retention)
    {
        _archive = archive;
        _session = session;
        _retention = retention;
        _saving = DrainAsync();
    }

    internal void Append(ArchiveEntry entry)
    {
        if (_pending.Count != 0 && !SameMinute(_pending[^1].Point, entry.Point))
        {
            // Pin only batches still in the live history if the disk is falling behind.
            if (_retention is { } window)
            {
                lock (_dequeue)
                    while (_queue.Reader.TryPeek(out var first) &&
                           entry.Point.SessionElapsed - first[^1].Point.SessionElapsed > window &&
                           _queue.Reader.TryRead(out _))
                        _archive.Warn(new IOException("Диск не успевает сохранять историю."));
            }
            _queue.Writer.TryWrite(_pending);
            _pending = [];
        }
        _pending.Add(entry);
    }

    private static bool SameMinute(HistoryPoint before, HistoryPoint after) =>
        before.CapturedAtUtc.UtcTicks / TimeSpan.TicksPerMinute == after.CapturedAtUtc.UtcTicks / TimeSpan.TicksPerMinute &&
        after.CapturedAtUtc >= before.CapturedAtUtc && after.Sequence == before.Sequence + 1 &&
        after.SessionElapsed - before.SessionElapsed < TimeSpan.FromMinutes(1);

    private async Task DrainAsync()
    {
        while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            List<ArchiveEntry>? batch;
            lock (_dequeue) _queue.Reader.TryRead(out batch);
            if (batch != null) Save(batch);
        }
    }

    private void Save(List<ArchiveEntry> batch)
    {
        try
        {
            using var owner = _archive.LockWriter();
            _archive.Save(_session, batch);
            var day = _archive.Day(batch[0].Point.CapturedAtUtc);
            if (_cleaned != day)
            {
                _archive.Expire();
                _cleaned = day;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or NotSupportedException or OverflowException or System.Text.Json.JsonException)
        {
            _archive.Warn(ex);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_pending.Count > 0) _queue.Writer.TryWrite(_pending);
        _queue.Writer.TryComplete();
        return new(_saving);
    }
}
