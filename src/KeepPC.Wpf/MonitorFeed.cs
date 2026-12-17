using System.IO;
using System.Text.Json;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

public sealed class MonitorFeed(MonitorSession session, PreferencesViewModel preferences, IUiDispatcher dispatcher, ILogger<MonitorFeed> log)
{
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
                            if (!token.IsCancellationRequested) dashboard.Display(report);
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
                            var report = await session.ReadAsync(new HistoryQuery(seconds, 3, 0), token);
                            token.ThrowIfCancellationRequested();
                            dashboard.Display(report);
                            seconds = Math.Max(2, (int)report.Period.TotalSeconds * 2);
                            await Task.Delay(report.Period, token);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException)
                    {
                        log.LogWarning(ex, "Прервано чтение истории");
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
            dashboard.ShowError("Сбор прерван. Перезапустите окно.");
        }
    }
}
