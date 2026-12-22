using System.Windows;
using System.Windows.Controls;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepPC.Wpf.Views;
using KeepShell.Automation;
using KeepShell.Services.Platform;

namespace KeepPC.Wpf;

internal static class NetworkGallery
{
    internal static HistoryReport Samples(HistoryReport report, string name)
    {
        if (name == "network-leaders")
        {
            int middle = (report.Samples.Count - 1) / 2;
            return report with
            {
                Samples = report.Samples.Select((p, index) =>
                    ShortList(p, index == middle - 1 ? 0 : index == middle + 1 ? 2 : 1, true)).ToArray()
            };
        }
        if (name != "network-limited" || report.Samples.Count < 4) return report;
        var samples = report.Samples.ToArray();
        samples[^2] = ShortList(samples[^2], 1, false);
        var limited = samples[^1];
        samples[^1] = limited with
        {
            TopNetwork = [],
            NetworkProcesses = [],
            Devices = limited.Devices with { Traffic = new(NetworkSource.AdministratorRequired, null) }
        };
        return report with { Samples = samples };
    }

    private static HistoryPoint ShortList(HistoryPoint point, int count, bool relay)
    {
        var apps = point.TopNetwork.Take(count).ToArray();
        var processes = NetworkProcess.Measured(apps);
        if (relay) processes = [.. processes, .. point.NetworkProcesses.Where(p => p.Traffic?.IsRelay == true).Take(1)];
        return point with
        {
            TopNetwork = apps,
            NetworkProcesses = processes,
            Devices = point.Devices with { Traffic = new(NetworkSource.Events, null) }
        };
    }

    internal static async Task<GalleryShot> CaptureAsync(Window window, GalleryContext context, string name, MonitorShellViewModel shell)
    {
        var view = (DashboardView)(ViewCapture.Find(window, "DashboardPage") ?? throw new InvalidOperationException("DashboardPage"));
        var page = shell.Dashboard;
        var network = page.Network ?? throw new InvalidOperationException("Нет сетевых показателей.");
        var preferences = shell.Preferences;
        var original = (preferences.LeaderCount, preferences.LeaderPid, preferences.DenseLeaders);
        var sum = page.Selected!.Fields.Cards.Single(c => c.Key == "sum");
        bool showSum = page.Visible(sum);
        try
        {
            if (name == "network-compact")
            {
                double normal = view.LeaderMeasure.ActualHeight;
                preferences.DenseLeaders = true;
                preferences.LeaderCount = 5;
                preferences.LeaderPid = false;
                page.SetCard(sum, true);
                await context.SettleAsync();
                if (!original.DenseLeaders && view.LeaderMeasure.ActualHeight >= normal)
                    throw new InvalidOperationException("Компактный режим не уменьшил высоту строки.");
            }
            var graph = view.Graph;
            var size = graph.RenderSize;
            if (graph.Hit(new Point(size.Width, size.Height / 2), page.LastIndex).Sample != page.LastIndex ||
                graph.Hit(new Point(size.Width / 2, size.Height / 2), page.LastIndex).Sample != (int)Math.Round(page.LastIndex / 2d))
                throw new InvalidOperationException("Середина или правый край графика не соответствуют времени замера.");

            if (name == "network-leaders")
            {
                int current = page.Cursor;
                foreach (int index in new[] { current - 1, current + 1, current })
                {
                    page.Seek(index);
                    await context.SettleAsync();
                    CheckSize();
                    int slot = network.Rows.Count - 1;
                    if (slot < 0 || !network.Rows[slot].IsRelay ||
                        view.TrafficRows.ItemContainerGenerator.ContainerFromIndex(slot) is not FrameworkElement relay ||
                        Math.Abs(relay.TranslatePoint(new(0, relay.ActualHeight), view.LeaderList).Y - view.LeaderList.ActualHeight) > 1)
                        throw new InvalidOperationException("Посредник сместился при изменении числа приложений.");
                }
            }
            if (name == "network-rates" && network.HasAdditional)
            {
                view.TrafficDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await context.SettleAsync();
                if (!network.Expanded || view.LeaderList.ScrollableHeight <= 0)
                    throw new InvalidOperationException("Не открылась прокрутка остальных процессов.");
                view.LeaderList.ScrollToEnd();
            }
            if (name == "network-limited")
            {
                page.Seek(page.LastIndex - 1);
                await context.SettleAsync();
                CheckSize();
                page.Seek(page.LastIndex);
            }
            view.DashboardScroll.ScrollToEnd();
            await context.SettleAsync(preserveScroll: true);
            var shot = context.Save(name);
            CheckSize();
            if (name is "network-leaders" or "network-rates") await CheckResourceSwitchAsync(view, page, context);
            return shot;

            void CheckSize()
            {
                if (size != graph.RenderSize)
                    throw new InvalidOperationException($"При изменении списка график изменился с {size} до {graph.RenderSize}.");
                double row = view.LeaderMeasure.ActualHeight;
                double visible = view.LeaderList.ActualHeight / row;
                if (row <= 0 || Math.Abs(visible - Math.Round(visible)) > 0.01)
                    throw new InvalidOperationException("Список обрезает нижнюю строку.");
                double height = Math.Max(view.LeaderList.ViewportHeight, row * network.Rows.Count);
                if (network.HasDetails && Math.Abs(view.NetworkList.ActualHeight - height) > 1)
                    throw new InvalidOperationException($"Высота строк сети {view.NetworkList.ActualHeight} отличается от общей {height}.");
            }
        }
        finally
        {
            network.Expanded = false;
            view.LeaderList.ScrollToHome();
            view.DashboardScroll.ScrollToHome();
            if (name == "network-compact")
            {
                page.SetCard(sum, showSum);
                (preferences.LeaderCount, preferences.LeaderPid, preferences.DenseLeaders) = original;
            }
        }
    }

    private static async Task CheckResourceSwitchAsync(DashboardView view, DashboardViewModel page, GalleryContext context)
    {
        var network = page.Selected!;
        var cpu = page.Rows.First(row => row.Metric.Kind == ResourceKind.Cpu);
        var cards = cpu.Fields.Cards;
        var layout = Layout();
        if (view.LeaderIcon.ToolTip != null)
            throw new InvalidOperationException("Значок списка перекрывает подсказку со скоростями сети.");
        page.Selected = cpu;
        var original = cards.Select(card => (Field: card, Visible: page.Visible(card))).ToArray();
        try
        {
            foreach (var card in cards) page.SetCard(card, GalleryPages.IsCpuCard(card));
            await context.SettleAsync();
            if (page.Cards.Count != 4)
                throw new InvalidOperationException("Для сравнения с сетью нужны четыре карточки ЦП.");
            if (view.ReceiveColumn.IsVisible || view.SendColumn.IsVisible || view.TrafficDetails.IsVisible)
                throw new InvalidOperationException("Сетевые элементы остались в заголовке ЦП.");
            if (view.LeaderIcon.ToolTip is not "Процессы ПК")
                throw new InvalidOperationException("Пропала подпись значка списка процессов ЦП.");
            if (layout != Layout())
                throw new InvalidOperationException($"При смене ресурса сетка сместилась с {layout} до {Layout()}.");
            if (Math.Abs(view.ResourceLeaders.ActualHeight - page.Leaders.Count * view.LeaderMeasure.ActualHeight) > 1)
                throw new InvalidOperationException("Высота строк ЦП отличается от высоты строк сети.");
        }
        finally
        {
            foreach (var card in original) page.SetCard(card.Field, card.Visible);
            page.Selected = network;
        }

        (double GraphBottom, double Cards, Point History, double List) Layout() =>
            (view.Graph.TranslatePoint(new Point(0, view.Graph.ActualHeight), view.GraphPanel).Y,
                view.Cards.ActualHeight, view.LeaderHistory.TranslatePoint(default, view.GraphPanel), view.LeaderList.ActualHeight);
    }
}
