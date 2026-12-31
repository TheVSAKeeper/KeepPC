using System.Diagnostics;
using System.Text.Json;
using KeepPC.Core;
using KeepPC.Windows;

namespace KeepPC.Monitor;

internal sealed class UsageCollector : IAsyncDisposable
{
    private readonly ForegroundMonitor _focus = new();
    private readonly UsageHistory _history;
    private readonly Lock _gate = new();

    private readonly UsageStore? _store;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private volatile string? _warning;
    private bool _canSave;

    internal UsageCollector(Guid session, TimeSpan period, TimeSpan? retention, string? directory)
    {
        _history = new(session, _focus.SessionId, period, retention, ForegroundMonitor.ApplicationKey);
        if (directory != null)
        {
            _store = new(directory);
            try
            {
                _store.Open();
                _store.RemovePending();
                _store.Restore(_history.Days);
                _canSave = true;
            }
            catch (Exception ex) when (StorageError(ex))
            {
                _warning = "Не удалось открыть дневные итоги. Данные этого сеанса остаются в памяти.";
            }
        }
    }

    private static bool StorageError(Exception ex)
    {
        if (ex is not (IOException or JsonException or UnauthorizedAccessException or InvalidDataException)) return false;
        Trace.TraceError("Ошибка дневной статистики KeepPC: {0}", ex);
        return true;
    }

    internal async Task SavePeriodicallyAsync(CancellationToken token)
    {
        if (_store == null) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            await FlushAsync().ConfigureAwait(false);
    }

    internal async Task FlushAsync()
    {
        if (_store == null) return;
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_canSave) return;
            Dictionary<DateOnly, UsageDay> batch = [];
            lock (_gate)
            {
                foreach (var date in _history.Dirty)
                {
                    var day = _history.Days[date];
                    batch.Add(date, new UsageDay
                    {
                        From = day.From,
                        Until = day.Until,
                        Observed = day.Observed,
                        KnownFocus = day.KnownFocus,
                        HasGaps = day.HasGaps,
                        Apps = new(day.Apps)
                    });
                }
                _history.Dirty.Clear();
            }
            try
            {
                if (batch.Count == 0) return;
                _store.RemovePending();
                foreach (var (date, day) in batch) _store.Write(date, day);
                _warning = null;
            }
            catch (Exception ex) when (StorageError(ex))
            {
                lock (_gate) _history.Dirty.UnionWith(batch.Keys);
                _warning = "Не удалось сохранить дневные итоги. Сборщик повторит попытку.";
            }
        }
        finally { _writing.Release(); }
    }

    internal async Task ClearAsync()
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            _store?.Clear();
            lock (_gate) _history.Clear();
            _canSave = true;
            _warning = null;
        }
        catch (Exception ex) when (StorageError(ex))
        {
            _warning = "Не удалось очистить всю историю использования. Проверьте доступ к папке данных.";
        }
        finally { _writing.Release(); }
    }

    internal void Append(LiveSample sample, long sequence)
    {
        var focus = _focus.Read();
        lock (_gate) _history.Append(sample.Processes, DateTimeOffset.UtcNow, sequence, focus);
    }

    internal UsageReport Read(UsagePeriod period)
    {
        lock (_gate) return _history.Read(period, DateOnly.FromDateTime(DateTime.Now)) with { Warning = _warning };
    }

    public async ValueTask DisposeAsync()
    {
        _focus.Dispose();
        await FlushAsync().ConfigureAwait(false);
        _store?.Dispose();
        _writing.Dispose();
    }
}
