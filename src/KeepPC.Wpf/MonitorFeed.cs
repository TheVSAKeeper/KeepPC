using System.IO;
using System.ComponentModel;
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

    internal async Task<UsageReport> ReadUsageAsync(UsagePeriod period, CancellationToken token, bool clear)
    {
        try
        {
            var report = clear ? await session.ClearUsageAsync(period, token) : await session.ReadUsageAsync(period, token);
            if (report.Warning != null) log.LogWarning("Статистика приложений за {Period}: {Warning}", period, report.Warning);
            return report;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            log.LogWarning(ex, "Не удалось получить статистику приложений за {Period}", period);
            throw;
        }
    }

    internal LaunchLabels Labels => processes.Labels;
    internal HistoryArchive? Archive => session.Archive;
    internal bool Recording => session.RecordArchive;

    private void RecognitionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(preferences.RecognizeLaunches)) return;
        Labels.Enable(preferences.RecognizeLaunches);
        processes.UpdateOrigins();
    }

    private async Task ObserveLabelsAsync(HistoryReport report)
    {
        try
        {
            if (await Labels.ObserveAsync(report)) processes.UpdateOrigins();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            log.LogWarning("Не удалось распознать назначение процесса");
        }
    }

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
        await using var sensors = new HardwareSampler(() => dashboard.SensorRequest, log);
        Probe = probe.StartAsync;
        var period = TimeSpan.FromSeconds(preferences.PeriodSeconds);
        session.RecordArchive = preferences.RecordArchive;
        TimeSpan? retention = preferences.WholeSession ? null : TimeSpan.FromMinutes(preferences.RetentionMinutes);
        Labels.Enable(preferences.RecognizeLaunches);
        preferences.PropertyChanged += RecognitionChanged;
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
                            if (Labels.Enabled) _ = ObserveLabelsAsync(report);
                            dashboard.Display(report);
                            if (report.LatestProcesses is { } entries && report.Samples.Count > 0)
                            {
                                var point = report.Samples[^1];
                                Readings?.Update(point.CapturedAtUtc, entries);
                                if (processes.NeedsSample) _ = ShowProcessesAsync(point, entries, report.WindowActivity);
                            }
                        }), () => preferences.LeaderCount, updateHistoryPath,
                        ex => log.LogWarning(ex, "Не удалось сохранить или восстановить историю обновления"),
                        () => _historySaved = true, sensors.Take);
                    return;
                }
                catch (MonitorBusyException)
                {
                    dashboard.SensorReader = true;
                    _reading = true;
                    try
                    {
                        int seconds = 0;
                        bool compact = false;
                        while (!token.IsCancellationRequested)
                        {
                            bool full = seconds > 0 && (processes.NeedsSample || Readings is { CanTrack: true } || Labels.Enabled);
                            var report = full
                                ? await session.ReadForWindowAsync(seconds, compact, token, preferences.LeaderCount)
                                : await session.ReadAsync(new HistoryQuery(seconds, preferences.LeaderCount, 0), token);
                            compact = report.SupportsWindowQuery;
                            token.ThrowIfCancellationRequested();
                            if (Labels.Enabled) _ = ObserveLabelsAsync(report);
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
                    finally
                    {
                        _reading = false;
                        dashboard.SensorReader = false;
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
            preferences.PropertyChanged -= RecognitionChanged;
            Labels.Enable(false);
            Probe = null;
            await probe.DrainAsync();
        }
    }
}
