using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepPC.Wpf.Views;
using KeepShell.Services.Platform;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class LaunchProbe
{
    internal static async Task RunAsync(WindowHost host)
    {
        await CheckLongPathAsync(host.Run);
        await host.StartAsync(owner: true);
        var page = host.Shell.Dashboard;
        var labels = new LaunchLabels();
        labels.Enable(true);
        ProcessLiveEntry entry;
        await using (var worker = new ProbeWorker())
        {
            await worker.WaitForReadyAsync();
            await host.NextAsync(page.LastSequence + 1);
            var report = page.Report!;
            entry = report.LatestProcesses!.Single(p => p.Pid == worker.Pid && p.StartedAtUtc == worker.Started);
            // Only inspect the command of this child, even on a machine with other dotnet hosts.
            await labels.ObserveAsync(report with { LatestProcesses = [entry] });
            Require(labels.For(entry) == "KeepPC.Benchmarks.dll · Запуск" &&
                ProcessDetails.Purpose(entry with { StartedAtUtc = worker.Started.AddSeconds(-1) }) == null,
                "Не удалось безопасно определить назначение запуска.");
        }
        await host.NextAsync(page.LastSequence + 1);
        var usage = await host.Session.ReadUsageAsync(UsagePeriod.Today, CancellationToken.None);
        using var current = Process.GetCurrentProcess();
        var key = Windows.ForegroundMonitor.ApplicationKey(current.Id, new DateTimeOffset(current.StartTime));
        var app = usage.Rows.SingleOrDefault(r => r.Identity == key);
        var peers = page.Report!.LatestProcesses!.Where(p => p.Name == current.ProcessName && p.StartedAtUtc.HasValue &&
            Windows.ForegroundMonitor.ApplicationKey(p.Pid, p.StartedAtUtc.Value) == key).ToArray();
        host.Run.Record("usage", new
        {
            Applications = usage.Rows.Length,
            usage.Observed,
            usage.KnownFocus,
            Instances = peers.Length,
            app?.Total,
            OwnAnchor = app?.Intervals.Any(i => i.Pid == current.Id)
        });
        Require(usage.Observed > TimeSpan.Zero && app?.Total == usage.Observed &&
            app.Intervals.Any(i => peers.Any(p => p.Pid == i.Pid && p.StartedAtUtc == i.Started)),
            "Сборщик не учёл приложение или неверно выбрал запуск для графика.");
        await CheckLaunchAsync(host, entry, labels);
        labels.Enable(false);
        Require(labels.For(entry) == null, "Отключение распознавания не удалило подпись.");
        await CheckMenuAsync(host);
    }

    private static async Task CheckLongPathAsync(ProbeRun run)
    {
        // The first pooled buffer for a MAX_PATH request is normally 512 characters.
        var root = Directory.CreateDirectory(run.FileName(Guid.NewGuid().ToString("N")));
        try
        {
            string directory = root.FullName;
            while (directory.Length <= 512) directory = Path.Combine(directory, "путь с пробелами " + new string('x', 90));
            Directory.CreateDirectory(directory);
            string app = Path.ChangeExtension(typeof(ProbeWorker).Assembly.Location, null);
            foreach (string part in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll")
                .Concat([app + ".exe", app + ".runtimeconfig.json", app + ".deps.json"]))
                File.Copy(part, Path.Combine(directory, Path.GetFileName(part)));
            string file = Path.Combine(directory, Path.GetFileName(app) + ".exe");
            string extended = file.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + file[2..] : @"\\?\" + file;
            int code = await ProbeProcess.RunIsolatedAsync(extended, run.Folder, "--probe-worker", "path");
            Require(code == 0, $"Не пройдена проверка длинного пути процесса. Код {code}.");
            run.Record("pathLength", file.Length);
        }
        finally { root.Delete(recursive: true); }
    }

    internal static bool CheckOwnPath()
    {
        using var current = Process.GetCurrentProcess();
        var entry = MonitorFixture.Process(current.Id, "fixture", 0) with { StartedAtUtc = current.StartTime };
        string file = Environment.ProcessPath!;
        if (file.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) file = @"\\" + file[8..];
        else if (file.StartsWith(@"\\?\", StringComparison.Ordinal)) file = file[4..];
        return file.Length > 512 && string.Equals(ProcessDetails.Location(entry).Path, file, StringComparison.OrdinalIgnoreCase) &&
            ProcessDetails.Location(entry with { StartedAtUtc = current.StartTime.AddSeconds(-1) }).Path == null;
    }

    private static async Task CheckLaunchAsync(WindowHost host, ProcessLiveEntry entry, LaunchLabels labels)
    {
        var model = new ProcessHistoryViewModel(host.Window.Feed.ReadProcessesAsync, ProcessMetric.WorkingSet, labels.For);
        host.Shell.History.Show(model);
        host.Shell.NavigateByKey("history");
        try
        {
            await host.Run.ObserveAsync("open", () => model.OpenAsync(ProcessInstance.From(entry)));
            Require(!model.HasError && model.Selected?.Statistic.Pid == entry.Pid &&
                model.Selected.Detail == labels.For(entry) && model.Charts.Single().Series.Values[^1] == null,
                "Завершённый процесс потерян или его график продолжился.");
            model.Search = entry.Name;
            var selected = model.Selected;
            host.Shell.NavigateByKey("processes");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            host.Shell.NavigateByKey("history");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(host.Shell.History.Current == model && selected == model.Selected && model.Search == entry.Name,
                "При возврате потеряны запуск или фильтр.");
            model.Search = "";
            model.PeakCommand.Execute(null);
            await model.Pending;
            Require(model.AtSample && model.Rows.Length > 1 && model.Selected?.Statistic.Pid == entry.Pid,
                "Неверная таблица на пике.");
            var details = await model.InspectAsync(model.Selected!);
            Require(details?.Entry.StartedAtUtc == entry.StartedAtUtc && details?.Entry.Pid == entry.Pid &&
                details?.Family.ParentName == entry.ParentName, "Свойства относятся к другому запуску.");
            model.Seek(0);
            model.Seek(model.LastIndex);
            await model.Pending;
            Require(!model.HasError && model.Cursor == model.LastIndex &&
                model.Rows.All(r => r.Statistic.Pid != entry.Pid || r.Statistic.StartedAtUtc != entry.StartedAtUtc),
                "Поздний ответ заменил последний замер.");
            model.Mode = 0;
            await model.Pending;
            model.Grouped = true;
            await model.Pending;
            Require(!model.HasError && model.Rows.Length > 1 && model.Rows.All(r => r.Statistic.Pid == null),
                "Не получена сводка по именам.");
            host.Run.Record("navigation", new { Groups = model.Rows.Length, Samples = model.LastIndex + 1 });
        }
        finally { host.Shell.NavigateByKey("monitor"); }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task CheckMenuAsync(WindowHost host)
    {
        var page = host.Shell.Dashboard;
        var view = (DashboardView)ViewCapture.Find(host.Window, "DashboardPage")!;
        var graph = (TraceGraph)ViewCapture.Find(host.Window, "Graph")!;
        var location = new Point(graph.ActualWidth / 2, graph.ActualHeight / 2);
        var target = page.ProcessesAt(graph.Hit(location, page.LastIndex).Sample)!.Value;
        view.PrepareGraphMenu(graph, location);
        string time = target.Time.LocalDateTime.ToString("HH:mm:ss");
        var item = graph.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Header is string title &&
            title.Contains(time, StringComparison.Ordinal));
        var last = page.LastSequence;
        await host.NextAsync(last);

        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        var history = (ProcessHistoryViewModel)host.Shell.History.Current!;
        await history.Pending;
        Require(host.Shell.Selected?.Key == "history" && history.AtSample && history.Measure.Key == target.Metric &&
            history.Rows.Length > 1 && history.Time.Contains(time, StringComparison.Ordinal), "Меню открыло другой замер.");
        host.Run.Record("menu", new { Selected = target.Window.First, Current = page.LastSequence });
    }
}
