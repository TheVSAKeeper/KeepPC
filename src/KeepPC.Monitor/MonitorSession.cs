using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using KeepPC.Windows;

namespace KeepPC.Monitor;

public sealed class MonitorBusyException() : InvalidOperationException("Сборщик уже запущен.");

public sealed class MonitorSession
{
    // Negotiated via SupportsWindowQuery. Normal requests always use a nonnegative PID.
    private const int WindowPid = -1;
    private readonly string _name;

    public MonitorSession() : this(CurrentName()) { }

    internal MonitorSession(string name) => _name = name;

    private static string CurrentName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return $"KeepPC-v1-{identity.User!.Value}-{process.SessionId}";
    }

    public async Task<long> RunAsync(TimeSpan period, TimeSpan retention, int? count, CancellationToken token,
        Action<HistoryReport>? onSample = null, Func<int>? rankingSize = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        if (count is <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        token.ThrowIfCancellationRequested();
        using var owner = new Mutex(false, _name, out bool created);
        if (!created) throw new MonitorBusyException();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var history = new SampleHistory(period, retention, TimeProvider.System);
        var server = ServeAsync(history, lifetime.Token);
        long completed = 0;
        var sampler = Task.Run(() =>
        {
            foreach (var sample in WindowsSampler.Observe(period, lifetime.Token))
            {
                if (lifetime.IsCancellationRequested) break;
                history.Append(sample);
                onSample?.Invoke(history.Read(new HistoryQuery(0, rankingSize?.Invoke() ?? 3, 0), latestOnly: true));
                if (++completed == count) break;
            }
        });
        await Task.WhenAny(server, sampler).ConfigureAwait(false);
        await lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(server, sampler).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        return completed;
    }

    internal async Task ServeAsync(SampleHistory history, CancellationToken token)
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
                clients.Add(ReplyAsync(pipe, history, stop.Token));
                clients.RemoveAll(task => task.IsCompletedSuccessfully);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private static async Task ReplyAsync(NamedPipeServerStream pipe, SampleHistory history, CancellationToken token)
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
                var report = query.Pid == WindowPid
                    ? history.Read(query with { Pid = 0 }, fullLatestMemory: true)
                    : history.Read(query);
                await JsonSerializer.SerializeAsync(pipe, report, HistoryJsonContext.Default.HistoryReport, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (IOException) { /* A reader disconnected. */ }
            catch (ArgumentOutOfRangeException) { /* Reject a malformed query. */ }
        }
    }

    public async Task<HistoryReport> ReadAsync(HistoryQuery query, CancellationToken token)
    {
        query.Validate();
        return await RequestAsync(query, token).ConfigureAwait(false);
    }

    public async Task<HistoryReport> ReadForWindowAsync(int seconds, bool compact, CancellationToken token, int top = 3)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);
        var query = compact ? new HistoryQuery(seconds, top, WindowPid) : new HistoryQuery(seconds, int.MaxValue, 0);
        var report = await RequestAsync(query, token).ConfigureAwait(false);
        if (report.Samples.Count == 0) return report;
        var entries = report.Samples[^1].TopMemory;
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
        if (compact) samples[^1] = samples[^1] with { TopMemory = entries.Take(top).ToArray() };
        return report with { Samples = samples, LatestProcesses = entries };
    }

    private async Task<HistoryReport> RequestAsync(HistoryQuery query, CancellationToken token)
    {
        using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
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
                await Task.Delay(TimeSpan.FromMilliseconds(1), token).ConfigureAwait(false);
            }
        }
        var bytes = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, query.Seconds);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), query.Top);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), query.Pid);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(pipe, HistoryJsonContext.Default.HistoryReport, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("Сборщик не вернул историю.");
    }
}
