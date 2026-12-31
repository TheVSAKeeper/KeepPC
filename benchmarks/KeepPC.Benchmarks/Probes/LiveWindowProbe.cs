using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KeepShell.Services.Platform;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class LiveWindowProbe
{
    internal static Task OwnerAsync(WindowHost host) => ObserveAsync(host, owner: true);

    internal static async Task MemoryAsync(WindowHost host)
    {
        var first = await host.StartAsync(owner: true);
        Require(host.Shell.NavigateByKey("monitor"), "Страница монитора недоступна.");
        await host.SettleAsync();
        await ObserveModeAsync(host, first, "monitor", owner: true);
    }

    internal static async Task ReaderAsync(WindowHost host)
    {
        await using var collector = new ProbeWorker(host.Id);
        await collector.WaitForReadyAsync();
        await ObserveAsync(host, owner: false);
        var before = await host.ReadAsync();
        await host.CloseAsync();
        HistoryReport after;
        do
        {
            await Task.Delay(before.Period);
            after = await host.ReadAsync();
        } while (before.SessionId == after.SessionId && before.LastSequence == after.LastSequence);
        Require(before.SessionId == after.SessionId && before.LastSequence < after.LastSequence,
            "Сборщик не продолжил работу после закрытия второго окна.");
        host.Run.Record("afterClose", new { From = before.LastSequence, To = after.LastSequence });
    }

    private static async Task ObserveAsync(WindowHost host, bool owner)
    {
        var first = await host.StartAsync(owner);
        int changes = 0;
        foreach (var mode in new[] { "monitor", "processes", "sensors", "history", "minimized", "settings" })
        {
            host.Window.WindowState = mode == "minimized" ? WindowState.Minimized : WindowState.Normal;
            if (mode != "minimized") Require(host.Shell.NavigateByKey(mode), "Страница недоступна.");
            await host.SettleAsync();
            if (mode == "sensors" && owner)
            {
                while (!host.Shell.Dashboard.Points.Any(p => p.Devices.Sensors != null))
                    await host.NextAsync(host.Shell.Dashboard.LastSequence);
                var frame = host.Shell.Dashboard.Points.Last(p => p.Devices.Sensors != null).Devices.Sensors!;
                host.Run.Record("hardware", new
                {
                    Devices = frame.Devices.Length,
                    Temperatures = frame.Devices.Sum(d => d.Values.Count(v => v.Unit == "°C" && v.Value.HasValue)),
                    Readings = frame.Devices.Sum(d => d.Values.Count(v => v.Value.HasValue)),
                    frame.Partial
                });
            }
            if (mode == "history")
            {
                var history = (ProcessHistoryViewModel)host.Shell.History.Current!;
                await history.Pending;
                var view = history.Usage!;
                await host.Run.ObserveAsync("usage-open", async () =>
                {
                    await view.EnsureAsync();
                    history.Mode = 2;
                    await host.SettleAsync();
                });
                Require(view.SessionId == first.SessionId && view.Rows.Length > 0, "Нет данных об использовании приложений.");
                var list = (ListBox)ViewCapture.Find(host.Window, "UsageRows")!;
                var latency = new double[20];
                for (int i = 0; i < latency.Length; i++)
                {
                    int index = (i + 1) % view.Rows.Length;
                    long start = Stopwatch.GetTimestamp();
                    await host.Window.Dispatcher.InvokeAsync(() => list.SelectedIndex = index, DispatcherPriority.Input);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    latency[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    Require(view.Selected == view.Rows[index] && ReferenceEquals(list.SelectedItem, view.Selected) && list.IsVisible,
                        "После выбора приложения показаны чужие интервалы.");
                }
                host.Run.Timings("usage-selection", latency);
                view.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(view.Rows)) changes++;
                };
            }
            await ObserveModeAsync(host, first, mode, owner);
            if (mode is "minimized" or "settings")
            {
                Require(changes == 0, "Обновилась скрытая таблица использования.");
                host.Run.Record(mode + "-usage-updates", changes);
            }
        }
    }

    private static async Task ObserveModeAsync(WindowHost host, HistoryReport first, string mode, bool owner)
    {
        var page = host.Shell.Dashboard;
        await host.NextAsync(page.LastSequence);
        var before = await host.ReadAsync();
        long start = page.LastSequence;
        await host.Run.ObserveAsync(mode, async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(host.Run.Seconds));
            await host.NextAsync(start);
        });
        var after = await host.ReadAsync();
        Require(host.Collecting == owner && page.Report?.SessionId == first.SessionId &&
            before.SessionId == first.SessionId && after.SessionId == first.SessionId &&
            after.LastSequence > before.LastSequence && page.LastSequence > start, "Окно не получило следующий замер.");
        host.Run.Record(mode + "-samples", new
        {
            WindowFrom = start,
            WindowTo = page.LastSequence,
            CollectorFrom = before.LastSequence,
            CollectorTo = after.LastSequence
        });
    }
}
