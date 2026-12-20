using System.Security.Cryptography;
using KeepPC.Cli.Formatting;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class PipeProbe
{
    private const int Samples = 3600;
    private const int Count = 330;

    internal static async Task RunAsync(ProbeRun run)
    {
        var history = MonitorFixture.Capture(Samples, null, DemoHistory.Workload(Count));
        string name = ProbeMonitor.Channel(Guid.NewGuid());
        using var owner = new Mutex(false, name, out bool created);
        Require(created, "Имя канала уже занято.");
        var session = new MonitorSession(name);
        using var stop = new CancellationTokenSource();
        var token = stop.Token;
        var server = session.ServeAsync(history, token);
        try
        {
            var window = await run.ObserveAsync("window", () => session.ReadForWindowAsync(60, true, token));
            Require(window.LatestProcesses?.Count == Count && window.Samples.Count == 60 &&
                window.Samples.All(p => p.TopMemory.Count == 3), "Неверные границы компактного запроса окна.");
            var legacy = await run.ObserveAsync("legacy", () => session.ReadForWindowAsync(2, false, token));
            Require(legacy.LatestProcesses?.Count == Count && legacy.LastSequence == window.LastSequence,
                "Запрос совместимости вернул неполные данные.");
            var query = new HistoryQuery(0, 3, 0);
            string key = window.SampleKey(Samples / 2);
            var point = await run.ObserveAsync("sample", () => session.ReadSampleAsync(query, key, token));
            Require(point.Samples.Single().Sequence == Samples / 2, "Получен другой замер.");
            var processes = new ProcessQuery(ProcessMetric.WorkingSet);
            var period = await run.ObserveAsync("statistics", () => session.ReadProcessesAsync(processes, token));
            var snapshot = await run.ObserveAsync("snapshot", () => session.ReadProcessesAsync(processes.At(key), token));
            Require(period.Rows.Length == Count && period.Samples.Length == Samples && snapshot.Snapshot?.Length == Count &&
                snapshot.Samples.Single().Sequence == Samples / 2, "Неполная статистика процессов.");

            await CompareAsync("minute", query with { Seconds = 60 });
            await CompareAsync("hour", query);
            await CompareAsync("pid", query with { Pid = window.LatestProcesses![0].Pid });
            await CompareAsync("all-rows", query with { Seconds = 1, Top = int.MaxValue });
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        async Task CompareAsync(string mode, HistoryQuery query)
        {
            var full = await run.ObserveAsync(mode + "-read", () => session.ReadAsync(query, token));
            int rows = query.Pid == 0 ? Math.Min(Count, query.Top) : 1;
            Require(full.Samples.Count == (query.Seconds == 0 ? Samples : query.Seconds) &&
                full.Samples.All(p => p.TopMemory.Count == rows &&
                    (query.Pid == 0 || p.TopMemory[0].Pid == query.Pid)), "Неверный состав выгрузки.");
            var peaks = await run.ObserveAsync(mode + "-peaks", () => session.ReadPeaksAsync(query, token));
            Require(ConsoleFormatter.ToJson(peaks) == ConsoleFormatter.ToJson(full.Peaks()), "Пики не совпали с историей.");
            byte[] expected = await FingerprintAsync(output =>
            {
                ConsoleFormatter.WriteHistory(output, full);
                return Task.CompletedTask;
            });
            byte[] actual = await run.ObserveAsync(mode + "-export", () => FingerprintAsync(output =>
                HistoryExport.WriteAsync(output, session.ReadBatchesAsync(query, token), token)));
            Require(expected.SequenceEqual(actual), $"Различается JSON при потоковом экспорте ({mode}).");
        }
    }

    private static async Task<byte[]> FingerprintAsync(Func<Stream, Task> write)
    {
        using var hash = SHA256.Create();
        await using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        await write(sink);
        await sink.FlushFinalBlockAsync();
        return hash.Hash!;
    }
}
