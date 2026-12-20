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
            return report with
            {
                Samples = report.Samples.Select(p => p with
                {
                    TopNetwork = p.TopNetwork.Take(1).ToArray(),
                    NetworkProcesses = p.NetworkProcesses.Where(process => process.Traffic?.IsRelay == true).Take(1).ToArray(),
                    Devices = p.Devices with { Traffic = new(NetworkSource.Events, null) }
                }).ToArray()
            };
        if (name != "network-limited" || report.Samples.Count < 4) return report;
        var samples = report.Samples.ToArray();
        var single = samples[^2];
        samples[^2] = single with
        {
            TopNetwork = single.TopNetwork.Take(1).ToArray(),
            NetworkProcesses = [],
            Devices = single.Devices with { Traffic = new(NetworkSource.Events, null) }
        };
        var limited = samples[^1];
        samples[^1] = limited with
        {
            TopNetwork = [],
            NetworkProcesses = [],
            Devices = limited.Devices with { Traffic = new(NetworkSource.AdministratorRequired, null) }
        };
        return report with { Samples = samples };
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
            double width = graph.PlotWidth;
            if (width >= graph.ActualWidth || graph.Hit(new Point(width, 0), page.LastIndex).Sample != page.LastIndex ||
                graph.Hit(new Point(graph.ActualWidth, 0), page.LastIndex).Sample != -1)
                throw new InvalidOperationException("Поле подписи скорости изменило выбор замера.");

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
                if (size != graph.RenderSize || width != graph.PlotWidth)
                    throw new InvalidOperationException($"При изменении списка график изменился с {size} до {graph.RenderSize}.");
                double row = view.LeaderMeasure.ActualHeight;
                double visible = view.LeaderList.ActualHeight / row;
                if (row <= 0 || Math.Abs(visible - Math.Round(visible)) > 0.01)
                    throw new InvalidOperationException("Список обрезает нижнюю строку.");
                double height = row * network.Rows.Count;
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
