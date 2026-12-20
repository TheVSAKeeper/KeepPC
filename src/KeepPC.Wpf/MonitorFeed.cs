using System.IO;
using System.Text.Json;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

public sealed class MonitorFeed(MonitorSession session, ProcessesViewModel processes, PreferencesViewModel preferences,
    IUiDispatcher dispatcher, ILogger<MonitorFeed> log, string? updateHistoryPath = null)
{
    private bool _reading;
    private bool _historySaved;
    private bool _updateArmed;
    private bool _readerAtShutdown;

    public bool CanApplyUpdate { get; private set; }

    internal Func<int, int, CancellationToken, Task<ProcessorActivity?>>? Probe { get; private set; }
    internal ProcessReadings? Readings { get; set; }

    internal Task<ProcessReport> ReadProcessesAsync(ProcessQuery query, CancellationToken token) =>
        session.ReadProcessesAsync(query, token);

    internal void ArmUpdateShutdown()
    {
        _readerAtShutdown = _reading;
        if (updateHistoryPath != null)
        {
            try { _updateArmed = session.ArmHistoryForUpdate(updateHistoryPath); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
            {
                log.LogWarning(ex, "Не удалось подготовить сохранение истории");
            }
        }
    }

    internal void CompleteUpdateShutdown(bool preparedIsCurrent)
    {
        CanApplyUpdate = preparedIsCurrent && (_updateArmed ? _historySaved : _readerAtShutdown);
        if (!CanApplyUpdate)
            log.LogWarning("Обновление KeepPC отложено. История не сохранена или подготовленный пакет изменился");
    }

    internal void ReportShutdownError(Exception ex) =>
        log.LogError(ex, "Не удалось завершить работу KeepPC перед обновлением");

    private async Task ShowProcessesAsync(HistoryPoint point, IReadOnlyList<KeepPC.Core.ProcessLiveEntry> entries,
        IReadOnlyDictionary<int, KeepPC.Core.ProcessActivity>? activity)
    {
        try { await processes.DisplayLiveAsync(entries, point, activity); }
        catch (Exception ex) { log.LogWarning(ex, "Не удалось обновить сведения о процессах"); }
    }

    public async Task WatchAsync(DashboardViewModel dashboard, CancellationToken token)
    {
        using var probe = new ProcessorProbe(token);
        Probe = probe.StartAsync;
        var period = TimeSpan.FromSeconds(preferences.PeriodSeconds);
        TimeSpan? retention = preferences.WholeSession ? null : TimeSpan.FromMinutes(preferences.RetentionMinutes);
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
                                if (processes.NeedsSample) _ = ShowProcessesAsync(point, entries, report.WindowActivity);
                            }
                        }), () => preferences.LeaderCount, updateHistoryPath,
                        ex => log.LogWarning(ex, "Не удалось сохранить или восстановить историю обновления"),
                        () => _historySaved = true);
                    return;
                }
                catch (MonitorBusyException)
                {
                    _reading = true;
                    try
                    {
                        int seconds = 0;
                        bool compact = false;
                        while (!token.IsCancellationRequested)
                        {
                            bool full = seconds > 0 && (processes.NeedsSample || Readings is { CanTrack: true });
                            var report = full
                                ? await session.ReadForWindowAsync(seconds, compact, token, preferences.LeaderCount)
                                : await session.ReadAsync(new HistoryQuery(seconds, preferences.LeaderCount, 0), token);
                            compact = report.SupportsWindowQuery;
                            token.ThrowIfCancellationRequested();
                            if (report.LatestProcesses is { } entries && report.Samples.Count > 0)
                            {
                                var point = report.Samples[^1];
                                Readings?.Update(point.CapturedAtUtc, entries);
                                if (processes.NeedsSample) _ = ShowProcessesAsync(point, entries, report.WindowActivity);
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
                    finally { _reading = false; }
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
