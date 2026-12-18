using System.IO;
using System.Text.Json;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

public sealed class MonitorFeed(MonitorSession session, ProcessesViewModel processes, PreferencesViewModel preferences, IUiDispatcher dispatcher, ILogger<MonitorFeed> log)
{
    internal ProcessReadings? Readings { get; set; }

    private async Task ShowProcessesAsync(HistoryPoint point, IReadOnlyList<KeepPC.Core.ProcessLiveEntry> entries)
    {
        try { await processes.DisplayLiveAsync(entries, point); }
        catch (Exception ex) { log.LogWarning(ex, "Не удалось обновить сведения о процессах"); }
    }

    public async Task WatchAsync(DashboardViewModel dashboard, CancellationToken token)
    {
        var period = TimeSpan.FromSeconds(preferences.PeriodSeconds);
        var retention = TimeSpan.FromMinutes(preferences.RetentionMinutes);
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await session.RunAsync(period, retention, null, token,
                        report => dispatcher.Invoke(() =>
                        {
                            if (token.IsCancellationRequested) return;
                            dashboard.Display(report);
                            if (report.LatestProcesses is { } entries && report.Samples.Count > 0)
                            {
                                var point = report.Samples[^1];
                                Readings?.Update(point.CapturedAtUtc, entries);
                                if (processes.NeedsSample) _ = ShowProcessesAsync(point, entries);
                            }
                        }));
                    return;
                }
                catch (MonitorBusyException)
                {
                    try
                    {
                        int seconds = 0;
                        while (!token.IsCancellationRequested)
                        {
                            bool full = seconds > 0 && (processes.NeedsSample || Readings is { Paused: false, CanTrack: true });
                            var report = await session.ReadAsync(new HistoryQuery(seconds, full ? int.MaxValue : 3, 0), token);
                            token.ThrowIfCancellationRequested();
                            if (full && report.Samples.Count > 0)
                            {
                                var point = report.Samples[^1];
                                Readings?.Update(point.CapturedAtUtc, point.TopMemory);
                                if (processes.NeedsSample) _ = ShowProcessesAsync(point, point.TopMemory);
                                report = report with
                                {
                                    Samples = report.Samples.Select(p => p with
                                    {
                                        TopMemory = p.TopMemory.Take(3).ToArray(),
                                        TopCpu = p.TopCpu.Take(3).ToArray(),
                                        TopDisk = p.TopDisk.Take(3).ToArray(),
                                        TopNetwork = p.TopNetwork.Take(3).ToArray(),
                                        TopGraphics = p.TopGraphics.ToDictionary(pair => pair.Key, pair => pair.Value.Take(3).ToArray()),
                                        TopIo = p.TopIo.Take(3).ToArray()
                                    }).ToArray()
                                };
                            }
                            dashboard.Display(report);
                            seconds = Math.Max(2, (int)report.Period.TotalSeconds * 2);
                            await Task.Delay(report.Period, token);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException)
                    {
                        log.LogWarning(ex, "Прервано чтение истории");
                        processes.Disconnect();
                        Readings?.Clear("Нет связи со сборщиком");
                        dashboard.ShowError("Нет связи со сборщиком. Повторное подключение…");
                        await Task.Delay(period, token);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            log.LogError(ex, "Сбор прерван");
            processes.Disconnect();
            Readings?.Clear("Сбор прерван");
            dashboard.ShowError("Сбор прерван. Перезапустите окно.");
        }
    }
}
