using System.IO;
using System.Text.Json;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

public sealed class MonitorFeed(MonitorSession session, ProcessesViewModel processes, PreferencesViewModel preferences, IUiDispatcher dispatcher, ILogger<MonitorFeed> log)
{
    internal Func<int, int, CancellationToken, Task<string>>? Probe { get; private set; }
    internal ProcessReadings? Readings { get; set; }

    private async Task ShowProcessesAsync(HistoryPoint point, IReadOnlyList<KeepPC.Core.ProcessLiveEntry> entries)
    {
        try { await processes.DisplayLiveAsync(entries, point); }
        catch (Exception ex) { log.LogWarning(ex, "Не удалось обновить сведения о процессах"); }
    }

    public async Task WatchAsync(DashboardViewModel dashboard, CancellationToken token)
    {
        using var probe = new ProcessorProbe(token);
        Probe = probe.StartAsync;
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
                        }), () => preferences.LeaderCount);
                    return;
                }
                catch (MonitorBusyException)
                {
                    try
                    {
                        int seconds = 0;
                        bool compact = false;
                        while (!token.IsCancellationRequested)
                        {
                            bool full = seconds > 0 && (processes.NeedsSample || Readings is { Paused: false, CanTrack: true });
                            var report = full
                                ? await session.ReadForWindowAsync(seconds, compact, token, preferences.LeaderCount)
                                : await session.ReadAsync(new HistoryQuery(seconds, preferences.LeaderCount, 0), token);
                            compact = report.SupportsWindowQuery;
                            token.ThrowIfCancellationRequested();
                            if (report.LatestProcesses is { } entries && report.Samples.Count > 0)
                            {
                                var point = report.Samples[^1];
                                Readings?.Update(point.CapturedAtUtc, entries);
                                if (processes.NeedsSample) _ = ShowProcessesAsync(point, entries);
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
        finally
        {
            Probe = null;
            await probe.DrainAsync();
        }
    }
}
