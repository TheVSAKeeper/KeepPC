using System.Windows.Media;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepShell.Services.Platform;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class ReplayProbe
{
    internal static async Task RunAsync(WindowHost host)
    {
        const int length = 10 * 3600;
        var clock = new HistoryClock();
        var history = new SampleHistory(MonitorFixture.Period, null, clock);
        clock.Advance(history, length, DemoHistory.Frame);
        var query = new HistoryQuery(0, 3, 0);
        var report = history.Read(query);
        var page = host.Shell.Dashboard;
        await host.ShowAsync("monitor");
        host.Run.Measure("open", () => page.Display(report));
        await host.SettleAsync();
        Require(page.Ready && page.LastIndex == 60, "Неверный начальный диапазон.");
        host.Run.Measure("ranges", () =>
        {
            foreach (int last in new[] { 300, 900, 1800, 3600, length - 1 })
            {
                page.ToggleRangeCommand.Execute(null);
                Require(page.LastIndex == last, "Не удалось переключить диапазон.");
            }
        });
        await host.SettleAsync();
        var resources = page.Rows.DistinctBy(row => row.Metric.Kind).ToArray();
        Require(resources.Length == 5, "Отсутствуют графики ресурсов.");
        foreach (var row in resources)
        {
            page.Selected = row;
            await host.SettleAsync();
            await host.FramesAsync(row.Metric.Kind.ToString(), 10, _ =>
            {
                clock.Advance(history, 1, DemoHistory.Frame);
                page.Display(history.Read(query, latestOnly: true));
            });
            Require(page.LastSequence == clock.Seconds && page.LastIndex == clock.Seconds - 1 &&
                page.Chart?.Values.Count == clock.Seconds && page.Cards.Count > 0 &&
                page.ProcessesAt(0)?.Window.First == 1, "Обновление потеряло начало сеанса или текущий замер.");
            switch (row.Metric.Kind)
            {
                case ResourceKind.Cpu:
                    Require(page.Chart!.Processors.Count == 16, "Недоступны графики логических процессоров.");
                    var chart = page.Chart;
                    int plotted = host.Run.Measure("grid-extrema", () => chart.Processors.Sum(line =>
                        TraceGraph.PixelExtrema(line.Values, 0, 100, chart.BreakBefore).Count()));
                    Require(plotted is > 0 and <= 16 * (2 * 100 + 2), "Сетка не учитывает ширину графиков.");
                    break;
                case ResourceKind.Graphics:
                    Require(page.MultiGraph && page.GraphicsPlots.All(p => p.Chart?.Values.Count == clock.Seconds),
                        "Неполный обзор графики.");
                    break;
                case ResourceKind.Network:
                    Require(page.Chart is { SpeedMark: > 0 } && page.Chart.Secondary.Count == clock.Seconds,
                        "Пропала шкала скорости или второй ряд.");
                    var graph = (TraceGraph)ViewCapture.Find(host.Window, "Graph")!;
                    double pixel = 1 / VisualTreeHelper.GetDpi(graph).DpiScaleX;
                    int hit = graph.Hit(new(graph.ActualWidth - pixel, graph.ActualHeight / 2), page.LastIndex).Sample;
                    Require(hit == page.LastIndex, $"Последний пиксель сети выбрал замер {hit} вместо {page.LastIndex}.");
                    break;
            }
        }

        page.Selected = resources.Single(r => r.Metric.Kind == ResourceKind.Network);
        page.Seek(37);
        Require(page.Paused && page.ProcessesAt(page.Cursor)?.Window.First == 38 && page.Chart?.Values[37] == 62.5e6 &&
            page.Chart.Maximum == 75e6 && page.Chart.SpeedMark == 37.5e6,
            "Потерян ранний пик сети.");
        page.ToggleRangeCommand.Execute(null);
        Require(!page.Paused && page.LastIndex == 60 && page.ProcessesAt(page.Cursor)?.Window.First == clock.Seconds,
            "При возврате к минуте остался старый замер.");
    }
}
