using System.Windows;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class LiveWindowProbe
{
    internal static Task OwnerAsync(WindowHost host) => ObserveAsync(host, owner: true);

    internal static async Task ReaderAsync(WindowHost host)
    {
        await using var collector = new ProbeCollector(host.Id);
        await collector.WaitForSampleAsync();
        await ObserveAsync(host, owner: false);
        var before = await ReadAsync(host);
        await host.CloseAsync();
        HistoryReport after;
        do
        {
            await Task.Delay(before.Period);
            after = await ReadAsync(host);
        } while (before.SessionId == after.SessionId && before.LastSequence == after.LastSequence);
        Require(before.SessionId == after.SessionId && before.LastSequence < after.LastSequence,
            "Сборщик не продолжил работу после закрытия второго окна.");
        host.Run.Record("afterClose", new { From = before.LastSequence, To = after.LastSequence });
    }

    private static Task<HistoryReport> ReadAsync(WindowHost host) =>
        host.Session.ReadAsync(new HistoryQuery(2, 1, 0), CancellationToken.None);

    private static async Task ObserveAsync(WindowHost host, bool owner)
    {
        host.Window.Start(remember: false);
        var page = host.Shell.Dashboard;
        await NextAsync(page, 0);
        var first = await ReadAsync(host);
        Require(host.Collecting == owner && first.SessionId == page.Report?.SessionId,
            "Не совпали владелец сборщика и источник данных окна.");
        host.Run.Record("collector", new { Owner = owner, PeriodSeconds = first.Period.TotalSeconds });
        foreach (var mode in new[] { "monitor", "processes", "minimized", "settings" })
        {
            host.Window.WindowState = mode == "minimized" ? WindowState.Minimized : WindowState.Normal;
            if (mode != "minimized") Require(host.Shell.NavigateByKey(mode), "Страница недоступна.");
            await host.SettleAsync();
            await NextAsync(page, page.LastSequence);
            var before = await ReadAsync(host);
            long start = page.LastSequence;
            await host.Run.ObserveAsync(mode, async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(host.Run.Seconds));
                await NextAsync(page, start);
            });
            var after = await ReadAsync(host);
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

    private static async Task NextAsync(DashboardViewModel page, long previous)
    {
        while (page.LastSequence <= previous)
        {
            Require(!page.Disconnected, "Окно потеряло связь со сборщиком.");
            await Task.Delay(MonitorFixture.Period / 10);
        }
    }
}
