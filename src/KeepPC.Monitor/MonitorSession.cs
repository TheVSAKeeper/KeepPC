using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text.Json;
using KeepPC.Core;
using KeepPC.Windows;

namespace KeepPC.Monitor;

public sealed class MonitorBusyException() : InvalidOperationException("Сборщик уже запущен.");

public sealed class MonitorSession
{
    // Negotiated via SupportsWindowQuery. Normal requests always use a nonnegative PID.
    private const int WindowPid = -1;
    private const int SamplePid = -2;
    private const int PeaksPid = -3;
    private const int BatchesPid = -4;
    private const int ProcessesPid = -5;
    private const int UsagePid = -6;
    private const byte QueryProtocol = 1;
    private const int SampleRequestSize = 4 + 16 + 8;
    private readonly string _name;
    private readonly Func<TimeSpan, CancellationToken, IEnumerable<LiveSample>> _observe;
    private readonly Lock _ownerGate = new();
    private SampleHistory? _ownedHistory;
    private string? _checkpointPath;

    public MonitorSession() : this(CurrentName()) { }

    public string? UsageDirectory { get; init; }
    public HistoryArchive? Archive { get; init; }
    public bool RecordArchive { get; set; } = true;

    internal MonitorSession(string name, Func<TimeSpan, CancellationToken, IEnumerable<LiveSample>>? observe = null)
    {
        _name = name;
        _observe = observe ?? WindowsSampler.Observe;
    }

    private static string CurrentName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return $"KeepPC-v1-{identity.User!.Value}-{process.SessionId}";
    }

    public bool ArmHistoryForUpdate(string path)
    {
        lock (_ownerGate)
        {
            if (_ownedHistory == null) return false;
            _checkpointPath = Path.GetFullPath(path);
            return true;
        }
    }

    public void DisarmHistoryForUpdate()
    {
        lock (_ownerGate) _checkpointPath = null;
    }

    public Task<long> RunAsync(TimeSpan period, TimeSpan? retention, int? count, CancellationToken token,
        Action<HistoryReport>? onSample = null, Func<int>? rankingSize = null,
        string? restoreHistoryPath = null, Action<Exception>? onHistoryError = null, Action? onHistorySaved = null,
        Func<SensorFrame?>? readSensors = null) =>
        RunCollectorAsync(period, retention, count, token, readSensors == null ? _observe : (step, stop) => Enriched(step, stop, readSensors), onSample, rankingSize,
            restoreHistoryPath, onHistoryError, onHistorySaved);

    private IEnumerable<LiveSample> Enriched(TimeSpan period, CancellationToken token, Func<SensorFrame?> read)
    {
        foreach (var sample in _observe(period, token))
            yield return read() is { } frame ? sample with { Devices = sample.Devices with { Sensors = frame } } : sample;
    }

    internal async Task<long> RunCollectorAsync(TimeSpan period, TimeSpan? retention, int? count, CancellationToken token,
        Func<TimeSpan, CancellationToken, IEnumerable<LiveSample>> observe, Action<HistoryReport>? onSample = null,
        Func<int>? rankingSize = null, string? restoreHistoryPath = null, Action<Exception>? onHistoryError = null,
        Action? onHistorySaved = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        if (retention is { } duration && duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retention));
        if (count is <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        token.ThrowIfCancellationRequested();
        using var owner = new Mutex(false, _name, out bool created);
        if (!created) throw new MonitorBusyException();
        var history = new SampleHistory(period, retention, TimeProvider.System);
        lock (_ownerGate) _ownedHistory = history;
        string? checkpoint;
        long completed;
        try
        {
            if (restoreHistoryPath != null)
            {
                await ReportHistoryErrorAsync(() => HistoryCheckpoint.RestoreForCollectorAsync(
                    Path.GetFullPath(restoreHistoryPath), history, _name, token), onHistoryError).ConfigureAwait(false);
                var restored = history.Read(new HistoryQuery(0, rankingSize?.Invoke() ?? 3, 0));
                if (restored.Samples.Count > 0) onSample?.Invoke(restored);
            }
            completed = await CollectAsync(history, period, count, token, observe, onSample, rankingSize).ConfigureAwait(false);
        }
        finally
        {
            lock (_ownerGate)
            {
                _ownedHistory = null;
                checkpoint = _checkpointPath;
                _checkpointPath = null;
            }
        }

        if (checkpoint != null && token.IsCancellationRequested)
            await ReportHistoryErrorAsync(async () =>
            {
                await history.Capture(_name, WindowsBoot.GetIdentifier()).SaveAsync(checkpoint).ConfigureAwait(false);
                onHistorySaved?.Invoke();
            }, onHistoryError).ConfigureAwait(false);
        return completed;
    }

    private static async Task ReportHistoryErrorAsync(Func<Task> operation, Action<Exception>? onError)
    {
        try { await operation().ConfigureAwait(false); }
        catch (Exception ex) when (onError != null && ex is IOException or InvalidDataException or
            UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            onError(ex);
        }
    }

    private async Task<long> CollectAsync(SampleHistory history, TimeSpan period, int? count, CancellationToken token,
        Func<TimeSpan, CancellationToken, IEnumerable<LiveSample>> observe, Action<HistoryReport>? onSample,
        Func<int>? rankingSize)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var usage = await Task.Run(() => new UsageCollector(history.SessionId, period, history.Retention, UsageDirectory),
            CancellationToken.None).ConfigureAwait(false);
        await using var cleanup = usage.ConfigureAwait(false);
        var archive = RecordArchive ? Archive?.Start(history.SessionId, history.Retention) : null;
        var server = ServeAsync(history, lifetime.Token, usage);
        var saving = usage.SavePeriodicallyAsync(lifetime.Token);
        long completed = 0;
        var sampler = Task.Run(() =>
        {
            foreach (var sample in observe(period, lifetime.Token))
            {
                if (lifetime.IsCancellationRequested) break;
                var entry = history.Append(sample);
                archive?.Append(entry);
                usage.Append(sample, history.LastSequence);
                onSample?.Invoke(history.Read(new HistoryQuery(0, rankingSize?.Invoke() ?? 3, 0), latestOnly: true));
                if (++completed == count) break;
            }
        });
        await Task.WhenAny(server, sampler).ConfigureAwait(false);
        await lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(server, sampler, saving).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            if (archive != null) await archive.DisposeAsync().ConfigureAwait(false);
        }
        return completed;
    }

    internal async Task ServeAsync(SampleHistory history, CancellationToken token, UsageCollector? usage = null)
    {
        var clients = new List<Task>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            while (!token.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
                clients.Add(ServeClientAsync(pipe, history, stop.Token, usage));
                clients.RemoveAll(task => task.IsCompleted);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private static async Task ServeClientAsync(NamedPipeServerStream pipe, SampleHistory history, CancellationToken token, UsageCollector? usage)
    {
        try { await ReplyAsync(pipe, history, token, usage).ConfigureAwait(false); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("History response failed: {0}", ex);
        }
    }

    private static async Task ReplyAsync(NamedPipeServerStream pipe, SampleHistory history, CancellationToken token, UsageCollector? usage)
    {
        using (pipe)
        {
            try
            {
                var bytes = new byte[12];
                await pipe.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                var query = new HistoryQuery(BinaryPrimitives.ReadInt32LittleEndian(bytes),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)));
                int requestPid = query.Pid;
                if (requestPid == UsagePid)
                {
                    if (usage == null || query.Seconds != 0 || !Enum.IsDefined((UsagePeriod)query.Top) || query.Top == 0) return;
                    await pipe.WriteAsync(new byte[] { QueryProtocol }, token).ConfigureAwait(false);
                    var operation = new byte[sizeof(int)];
                    await pipe.ReadExactlyAsync(operation, token).ConfigureAwait(false);
                    int action = BinaryPrimitives.ReadInt32LittleEndian(operation);
                    if (action == 1) await usage.ClearAsync().ConfigureAwait(false);
                    else if (action != 0) return;
                    var result = usage.Read((UsagePeriod)query.Top);
                    await JsonSerializer.SerializeAsync(pipe, result, HistoryJsonContext.Default.UsageReport, token).ConfigureAwait(false);
                    return;
                }
                if (requestPid == ProcessesPid)
                {
                    await pipe.WriteAsync(new byte[] { QueryProtocol }, token).ConfigureAwait(false);
                    var request = new byte[ProcessProtocol.Size];
                    await pipe.ReadExactlyAsync(request, token).ConfigureAwait(false);
                    var processes = history.ReadProcesses(ProcessProtocol.Decode(query, request), token);
                    await JsonSerializer.SerializeAsync(pipe, processes!, HistoryJsonContext.Default.ProcessReport, token).ConfigureAwait(false);
                    return;
                }
                if (requestPid == WindowPid) query = query with { Pid = 0 };
                else if (requestPid is SamplePid or PeaksPid or BatchesPid)
                {
                    await pipe.WriteAsync(new byte[] { QueryProtocol }, token).ConfigureAwait(false);
                    var request = new byte[requestPid == SamplePid ? SampleRequestSize : sizeof(int)];
                    await pipe.ReadExactlyAsync(request, token).ConfigureAwait(false);
                    query = query with
                    {
                        Pid = BinaryPrimitives.ReadInt32LittleEndian(request),
                        Sample = requestPid == SamplePid
                            ? new(new Guid(request.AsSpan(4, 16)), BinaryPrimitives.ReadInt64LittleEndian(request.AsSpan(20)))
                            : null
                    };
                }
                if (requestPid == BatchesPid)
                {
                    await JsonSerializer.SerializeAsync(pipe, history.ReadBatches(query, token),
                        HistoryJsonContext.Default.HistoryBatches, token).ConfigureAwait(false);
                    return;
                }
                var report = requestPid == PeaksPid
                    ? history.ReadPeaks(query, token)
                    : history.Read(query, fullLatestMemory: requestPid == WindowPid);
                await JsonSerializer.SerializeAsync(pipe, report, HistoryJsonContext.Default.HistoryReport, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (IOException) { /* A reader disconnected. */ }
            catch (ArgumentOutOfRangeException) { /* Reject a malformed query. */ }
        }
    }

    public async Task<HistoryReport> ReadAsync(HistoryQuery query, CancellationToken token, Action? onWaiting = null)
    {
        query.Validate();
        return await RequestAsync(query, token, onWaiting).ConfigureAwait(false);
    }

    public Task<UsageReport> ReadUsageAsync(UsagePeriod period, CancellationToken token, Action? onWaiting = null) =>
        RequestUsageAsync(period, false, token, onWaiting);

    public Task<UsageReport> ClearUsageAsync(UsagePeriod period, CancellationToken token) =>
        RequestUsageAsync(period, true, token, null);

    private async Task<UsageReport> RequestUsageAsync(UsagePeriod period, bool clear, CancellationToken token, Action? onWaiting)
    {
        if (period == UsagePeriod.None || !Enum.IsDefined(period)) throw new ArgumentOutOfRangeException(nameof(period));
        using var pipe = CreateClient();
        if (!await SendAsync(pipe, new(0, (int)period, clear ? 1 : 0), UsagePid, onWaiting, token).ConfigureAwait(false))
            throw new InvalidOperationException("Для статистики приложений обновите и перезапустите сборщик KeepPC.");
        var result = await JsonSerializer.DeserializeAsync(pipe, HistoryJsonContext.Default.UsageReport, token).ConfigureAwait(false);
        if (result == null || result.Period != period || result.Rows == null)
            throw new InvalidDataException("Сборщик не вернул статистику за выбранный период.");
        return result;
    }

    public async Task<ProcessReport> ReadProcessesAsync(ProcessQuery query, CancellationToken token,
        Action? onWaiting = null)
    {
        ProcessQuery.Validate(query);
        SampleHistory? history;
        lock (_ownerGate) history = _ownedHistory;
        if (history != null)
            return await Task.Run(() => history.ReadProcesses(query, token), token).ConfigureAwait(false)
                ?? throw SampleId.Unavailable();

        using var pipe = CreateClient();
        var header = new HistoryQuery(query.Seconds, (int)query.Metric, 0);
        if (!await SendAsync(pipe, header, ProcessesPid, onWaiting, token, query).ConfigureAwait(false))
            throw new InvalidOperationException("Для истории процессов обновите и перезапустите сборщик KeepPC.");
        var report = await JsonSerializer.DeserializeAsync(pipe, HistoryJsonContext.Default.ProcessReport, token).ConfigureAwait(false)
            ?? throw SampleId.Unavailable();
        if (report.Metric != query.Metric || report.ByName != query.ByName || report.Samples == null || report.Rows == null ||
            query.Window is { } window && (report.SessionId != window.SessionId || report.Window is not { } actual ||
                actual.Last != window.Last || actual.First < window.First))
            throw new InvalidDataException("Сборщик вернул другой период или показатель.");
        return report;
    }

    public async Task<HistoryReport> ReadSampleAsync(HistoryQuery query, string key, CancellationToken token, Action? onWaiting = null)
    {
        var id = SampleId.Parse(key);
        var report = await ReadAsync(query with { Sample = id }, token, onWaiting).ConfigureAwait(false);
        return report.SelectSample(id);
    }

    public Task<HistoryReport> ReadPeaksAsync(HistoryQuery query, CancellationToken token, Action? onWaiting = null)
    {
        query.Validate();
        return RequestAsync(query, token, onWaiting, peaks: true);
    }

    public async Task<HistoryReport> ReadForWindowAsync(int seconds, bool compact, CancellationToken token, int top = 3)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var query = compact ? new HistoryQuery(seconds, top, WindowPid) : new HistoryQuery(seconds, int.MaxValue, 0);
        var report = await RequestAsync(query, token).ConfigureAwait(false);
        if (report.Samples.Count == 0) return report;
        var entries = report.Samples[^1].IsRestored ? null : report.Samples[^1].TopMemory;
        // Older collectors only support one common limit for all rankings.
        var samples = compact ? report.Samples.ToArray() : report.Samples.Select(point => point with
        {
            TopMemory = point.TopMemory.Take(top).ToArray(),
            TopCpu = point.TopCpu.Take(top).ToArray(),
            TopDisk = point.TopDisk.Take(top).ToArray(),
            TopNetwork = point.TopNetwork.Take(top).ToArray(),
            TopGraphics = point.TopGraphics.ToDictionary(pair => pair.Key, pair => pair.Value.Take(top).ToArray()),
            TopIo = point.TopIo.Take(top).ToArray()
        }).ToArray();
        if (compact && entries != null) samples[^1] = samples[^1] with { TopMemory = entries.Take(top).ToArray() };
        return report with { Samples = samples, LatestProcesses = entries };
    }

    public async IAsyncEnumerable<HistoryReport> ReadBatchesAsync(HistoryQuery query,
        [EnumeratorCancellation] CancellationToken token, Action? onWaiting = null)
    {
        query.Validate();
        using var pipe = CreateClient();
        if (!await SendAsync(pipe, query, BatchesPid, onWaiting, token).ConfigureAwait(false))
        {
            yield return await ReadAsync(query, token, onWaiting).ConfigureAwait(false);
            yield break;
        }

        HistoryReport? header = null;
        long? previous = null;
        await foreach (var batch in JsonSerializer.DeserializeAsyncEnumerable(pipe, HistoryJsonContext.Default.HistoryReport,
            cancellationToken: token).ConfigureAwait(false))
        {
            if (batch == null || batch.Samples == null) throw new InvalidDataException("Сборщик не вернул историю.");
            var current = batch with { Samples = header?.Samples ?? [] };
            if (header != null && (header != current || previous == null || batch.Samples.Count == 0))
                throw new InvalidDataException("Во время передачи изменились границы истории.");
            if (header == null && query.Seconds == 0 && current.OldestAvailableSequence is long first &&
                (batch.Samples.Count == 0 ? first <= current.LastSequence : batch.Samples[0]?.Sequence != first))
                throw new InvalidDataException("Сборщик вернул неполную историю.");
            header ??= current;
            foreach (var point in batch.Samples)
            {
                if (point == null || !header.Contains(point) || previous.HasValue && point.Sequence != previous.Value + 1)
                    throw new InvalidDataException("Нарушена последовательность замеров.");
                previous = point.Sequence;
            }
            yield return batch;
        }
        if (header == null || previous.HasValue && previous != header.LastSequence)
            throw new InvalidDataException("Сборщик вернул неполную историю.");
    }

    private async Task<HistoryReport> RequestAsync(HistoryQuery query, CancellationToken token, Action? onWaiting = null, bool peaks = false)
    {
        using var pipe = CreateClient();
        int requestPid = peaks ? PeaksPid : query.Sample.HasValue ? SamplePid : query.Pid;
        if (!await SendAsync(pipe, query, requestPid, onWaiting, token).ConfigureAwait(false))
        {
            var full = await ReadAsync(query with { Sample = null }, token, onWaiting).ConfigureAwait(false);
            return peaks ? full.Peaks() : full;
        }
        return await JsonSerializer.DeserializeAsync(pipe, HistoryJsonContext.Default.HistoryReport, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("Сборщик не вернул историю.");
    }

    private NamedPipeClientStream CreateClient() => new(".", _name, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);

    private async Task<bool> SendAsync(NamedPipeClientStream pipe, HistoryQuery query, int requestPid,
        Action? onWaiting, CancellationToken token, ProcessQuery? processes = null)
    {
        int backoff = 16;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await pipe.ConnectAsync(0, token).ConfigureAwait(false);
                break;
            }
            catch (TimeoutException ex)
            {
                if (!Mutex.TryOpenExisting(_name, out var owner))
                    throw new InvalidOperationException("Сборщик не запущен. Запустите keeppc monitor.", ex);
                owner.Dispose();
                onWaiting?.Invoke();
                onWaiting = null;
                await Task.Delay(backoff, token).ConfigureAwait(false);
                backoff = Math.Min(1000, backoff * 2);
            }
        }
        var bytes = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, query.Seconds);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), query.Top);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), requestPid);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
        if (requestPid is SamplePid or PeaksPid or BatchesPid or ProcessesPid or UsagePid)
        {
            // Older collectors reject an unknown negative PID by closing the pipe without a response.
            if (await pipe.ReadAsync(bytes.AsMemory(0, 1), token).ConfigureAwait(false) == 0) return false;
            if (bytes[0] != QueryProtocol) throw new InvalidDataException("Неизвестный формат запроса истории.");
            if (processes.HasValue)
            {
                await pipe.WriteAsync(ProcessProtocol.Encode(processes.Value), token).ConfigureAwait(false);
                return true;
            }
            var request = new byte[requestPid == SamplePid ? SampleRequestSize : sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(request, query.Pid);
            if (query.Sample is { } sample)
            {
                sample.Session.TryWriteBytes(request.AsSpan(4, 16));
                BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(20), sample.Sequence);
            }
            await pipe.WriteAsync(request, token).ConfigureAwait(false);
        }
        return true;
    }
}
