using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class TableProbe
{
    internal static async Task RunAsync(WindowHost host)
    {
        if (host.Run.Monitor.HasValue)
        {
            await TableActions.RunAsync(host, host.Run.Monitor);
            return;
        }

        const int count = 330;
        var frame = DemoHistory.Workload(count);
        var points = MonitorFixture.Capture(DemoHistory.Length, null, frame).Read(new HistoryQuery(0, 3, 0)).Samples;
        var rows = points.Select(p => frame((int)p.Sequence).Processes).ToArray();
        var windows = rows[0].Where(p => p.Pid % 17 == 0).Select(p => p.Pid).ToHashSet();
        await host.ShowAsync("processes");
        var page = host.Shell.Processes;
        page.Display(rows[0], points[0], windows);
        foreach (var mode in new[] { "grouped", "flat", "cpu", "search" })
        {
            if (mode == "flat") page.Grouped = false;
            if (mode == "cpu") page.SortCommand.Execute("Cpu");
            if (mode == "search") page.Search = "app-2";
            await host.SettleAsync();
            await host.FramesAsync(mode, points.Count, i => page.Display(rows[i], points[i], windows));
            Require(page.Rows.Count > 0 && mode switch
            {
                "grouped" => page.Rows.Any(r => r.Group != null),
                "search" => page.Rows.All(r => r.Name.Contains(page.Search, StringComparison.Ordinal)),
                _ => page.Rows.Count(r => r.Instance != null) == count
            }, $"Неверный список процессов ({mode}).");
        }
        page.Search = "";
        await CheckSelectionAsync(host, page, MonitorFixture.Processes(count), points, windows);
        await TableActions.RunAsync(host, null);
        await CheckCellsAsync(host, page, MonitorFixture.Processes(count), points, windows);
    }

    private static async Task CheckCellsAsync(WindowHost host, ProcessesViewModel page, ProcessLiveEntry[] rows,
        IReadOnlyList<HistoryPoint> points, IReadOnlySet<int> windows)
    {
        static TextBlock[] Values(ListBoxItem item) =>
            Children<TextBlock>(item).Where(t => t.DataContext is ProcessCell).ToArray();

        const string prefix = "example-command-";
        var column = page.Columns.Single(c => c.Key == "Command");
        var table = Children<ListBox>(host.Window).Single(list => list.ItemsSource == page.Rows);
        var scroll = Children<ScrollViewer>(table).First();
        var details = rows.ToDictionary(p => p.Pid, p => new ProcessDetail(null, null, prefix + p.Pid, null, null, null, null));
        column.Visible = true;
        page.Display(rows, points[0], windows, details);
        scroll.ScrollToTop();
        await host.SettleAsync();
        var before = Children<ListBoxItem>(table).Where(item => item.IsVisible && item.DataContext is ProcessRow)
            .ToDictionary(item => item, item => (((ProcessRow)item.DataContext).Instance, Values(item)));
        scroll.PageDown();
        await host.SettleAsync();
        int recycled = 0, cells = 0, reused = 0;
        foreach (var (item, (previous, values)) in before)
        {
            if (!item.IsVisible || item.DataContext is not ProcessRow row || row.Instance == previous) continue;
            var current = Values(item);
            Require(current.Length == row.Cells.Count && current.Zip(row.Cells).All(pair =>
                pair.First.DataContext == pair.Second && pair.First.Text == pair.Second.Text &&
                Equals(pair.First.ToolTip, pair.Second.Text)), "После прокрутки остались данные прежнего процесса.");
            Require(current.Single(t => t.DataContext is ProcessCell { Key: "Command" }).Text == prefix + row.Pid,
                "Команда не соответствует PID строки.");
            recycled++;
            cells += current.Length;
            reused += current.Count(values.Contains);
        }
        Require(recycled > 0, "После прокрутки не использована повторно ни одна строка.");
        host.Run.Record("recycling", new { Rows = recycled, Cells = cells, ReusedCells = reused });

        column.Visible = false;
        page.Display(rows, points[1], windows);
        await host.SettleAsync();
        Require(!Children<TextBlock>(table).Any(t => t.Text.StartsWith(prefix, StringComparison.Ordinal) ||
            t.ToolTip is string tip && tip.StartsWith(prefix, StringComparison.Ordinal)),
            "В таблице осталась команда из скрытого столбца.");
    }

    private static async Task CheckSelectionAsync(WindowHost host, ProcessesViewModel page, ProcessLiveEntry[] rows,
        IReadOnlyList<HistoryPoint> points, IReadOnlySet<int> windows)
    {
        const int index = 140;
        page.Display(rows, points[0], windows);
        await host.SettleAsync();
        var table = Children<ListBox>(host.Window).Single(list => list.ItemsSource == page.Rows);
        var scroll = Children<ScrollViewer>(table).First();
        var selected = page.Rows[index];
        int pid = selected.Instance!.Value.Pid;
        int other = page.Rows[index + 1].Instance!.Value.Pid;
        var swapped = rows.ToArray();
        swapped[pid - 1] = rows[pid - 1] with { CpuPct = rows[other - 1].CpuPct };
        swapped[other - 1] = rows[other - 1] with { CpuPct = rows[pid - 1].CpuPct };
        table.ScrollIntoView(page.Rows[index + 5]);
        table.SelectedItem = selected;
        await host.SettleAsync();
        double offset = scroll.VerticalOffset;
        Require(offset > 0 && page.SelectedRow == selected, "Не выбрана строка после прокрутки.");

        page.SetShiftPause(true);
        page.Display(swapped, points[1], windows);
        Require(page.Paused && page.Rows[index] == selected, "Удержание Shift не заморозило таблицу.");
        page.SetShiftPause(false);
        for (int i = 1; i <= 21; i++)
        {
            page.Display(i % 2 == 1 ? swapped : rows, points[i], windows);
            await host.SettleAsync();
            int slot = index + i % 2;
            var item = table.ItemContainerGenerator.ContainerFromIndex(slot) as ListBoxItem;
            Require(scroll.VerticalOffset == offset && table.SelectedIndex == slot && item?.IsSelected == true &&
                item.DataContext == page.SelectedRow && page.SelectedRow?.Instance == selected.Instance &&
                AutomationProperties.GetHelpText(item) == selected.Pid &&
                Children<TextBlock>(item).Any(t => t.Text == selected.Pid && t.IsVisible),
                "Выбор, PID или прокрутка сместились при сортировке.");
        }

        page.PauseCommand.Execute(null);
        page.Display(rows, points[^1], windows);
        Require(page.Paused && table.SelectedIndex == index + 1, "Ручная пауза потеряла строку.");
        page.PauseCommand.Execute(null);
        page.PinCommand.Execute(selected);
        Require(page.Rows[0].Pinned && page.SelectedRow == page.Rows[0], "Закреплён другой процесс.");
        swapped[pid - 1] = swapped[pid - 1] with { StartedAtUtc = points[^1].CapturedAtUtc };
        page.Display(swapped, points[^1], windows);
        page.PinCommand.Execute(selected);
        await host.SettleAsync();
        Require(page.PinCount == 0 && table.SelectedIndex == -1 && page.EntryFor(selected) == null,
            "При повторном использовании PID выбор перешёл к другому запуску.");
    }

    internal static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }
}
