using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Automation;
using KeepShell.Services.Platform;

namespace KeepPC.Wpf;

internal sealed class MonitorGallery(MainWindow window, MonitorShellViewModel shell, string input, bool catalogOnly,
    GalleryUpdates preview) : IGalleryHost
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly HistoryReport _report = JsonSerializer.Deserialize<HistoryReport>(File.ReadAllText(input), Options)
        ?? throw new InvalidDataException("Нет данных истории.");

    private readonly ProcessDetails _details = new();
    public string AppName => "KeepPC";
    public string AppVersion => typeof(App).Assembly.GetName().Version!.ToString();
    public Window Window => window;
    public IReadOnlyList<GalleryCase> Cases { get; } = catalogOnly ? [new("settings", "theme-catalog")] :
    [
        new("monitor", "waiting"), new("monitor", "overview"), new("monitor", "cpu-cards"), new("monitor", "sample-hint"), new("monitor", "leaders"), new("monitor", "network"),
        new("monitor", "network-leaders"), new("monitor", "network-rates"),
        new("monitor", "total"), new("monitor", "graphics"), new("monitor", "disk"),
        new("processes", "traffic"), new("processes", "traffic-role"), new("processes", "traffic-limited"),
        new("processes", "history"), new("processes", "history-moment"), new("processes", "history-group"),
        new("processes", "history-family"), new("processes", "origins"),
        new("monitor", "leaders-menu"), new("monitor", "cpu-activity"), new("monitor", "cpu-menu"),
        new("monitor", "resource-list"), new("monitor", "resource-item"), new("monitor", "memory"), new("monitor", "cards"), new("monitor", "hover"), new("monitor", "cpu-hover"),
        new("monitor", "offline"), new("processes", "properties"), new("processes", "properties-paused"), new("processes", "properties-unavailable"), new("processes", "compact"), new("processes", "processes"), new("processes", "expanded"), new("processes", "flat"), new("processes", "columns"), new("processes", "resources"), new("processes", "older-collector"), new("processes", "handles"), new("processes", "pinned"), new("processes", "compare"), new("processes", "comparison-network"), new("processes", "comparison-replace"), new("processes", "comparison-waiting"), new("processes", "differences"), new("processes", "comparison-options"), new("comparison", "empty-comparison"), new("settings", "appearance"),
        new("settings", "title-filtered"), new("settings", "title-hidden"), new("settings", "window"),
        new("settings", "updates"), new("settings", "sampling"), new("settings", "sampling-session"), new("settings", "monitor"), new("logs", "logs"), new("diagnostics", "diagnostics"), new("about", "about"),
        new("features", "features"), new("features", "navigation"), new("features", "features-try"), new("features", "features-search"),
        new("features", "features-selected"), new("features", "features-release"), new("features", "features-empty"), new("features", "features-settings"),
        new("monitor", "update-pill"), new("monitor", "update-dialog"), new("monitor", "update-ready"), new("monitor", "update-error")
    ];

    public async Task<GalleryShot> CaptureAsync(GalleryCase item, GalleryContext context)
    {
        if (item.Name == "theme-catalog")
        {
            shell.NavigateByKey("settings");
            shell.Preferences.Sections.Restore("appearance");
            await shell.Preferences.ThemePacks!.OpenCatalogCommand.ExecuteAsync(null);
            var catalog = Application.Current.Windows.OfType<KeepShell.Views.ThemeCatalogWindow>().Single();
            try
            {
                await context.SettleAsync();
                var model = (KeepShell.ViewModels.ThemeCatalogWindowViewModel)catalog.DataContext;
                if (model.RefreshCommand.ExecutionTask is { } loading) await loading;
                await context.SettleAsync();
                return context.Save(catalog, item.Name);
            }
            finally { catalog.Close(); }
        }
        shell.NavigateByKey("monitor");
        var dashboard = shell.Dashboard;
        dashboard.Reset();
        if (item.Name != "waiting") dashboard.Display(_report);
        if (item.Name.StartsWith("update-", StringComparison.Ordinal))
        {
            preview.Show(item.Name switch
            {
                "update-ready" => KeepShell.Updates.UpdateStage.ReadyToApply,
                "update-error" => KeepShell.Updates.UpdateStage.Failed,
                _ => KeepShell.Updates.UpdateStage.Available
            });
            await context.SettleAsync();
            var dialog = item.Name == "update-pill" ? Task.CompletedTask : shell.Banner!.DetailsCommand.ExecuteAsync(null);
            try
            {
                await context.SettleAsync();
                return context.Save(window, item.Name);
            }
            finally
            {
                shell.Modal.RequestCancel();
                await dialog;
                preview.Show(KeepShell.Updates.UpdateStage.Idle);
            }
        }
        switch (item.Name)
        {
            case "cpu-menu":
            case "cpu-activity":
            case "cpu-hover":
                var cpu = dashboard.Rows.First(r => r.Metric.Kind == ResourceKind.Cpu);
                cpu.ModeIndex = 0;
                dashboard.Selected = cpu;
                break;
            case "total": dashboard.NextModeCommand.Execute(null); break;
            case "graphics": dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.Kind == ResourceKind.Graphics); break;
            case "disk": dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.Kind == ResourceKind.Disk); break;
            case "memory":
            case "cards":
                dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.Kind == ResourceKind.Memory);
                break;
            case "hover":
            case "network":
            case "network-leaders":
            case "network-rates":
                dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.Send != null) ?? dashboard.Selected;
                dashboard.Seek(dashboard.LastIndex / 2);
                break;
            case "offline": dashboard.ShowError("Нет связи со сборщиком. Повторяем подключение…"); break;
        }
        shell.Preferences.ShowTimeline = item.Name != "memory";
        shell.Preferences.CompactProcesses = item.Name == "compact";
        shell.Preferences.ShowTitleThemes = item.Name != "title-hidden";
        foreach (var button in shell.Preferences.TitleThemes.Buttons)
            button.Visible = item.Name != "title-filtered" || button.Theme.Key is "light" or "dark";
        if (item.Kind == "settings")
        {
            shell.Preferences.WholeSession = item.Name == "sampling-session";
            shell.Preferences.RecognizeLaunches = item.Name == "sampling-session";
            shell.Preferences.Sections.Restore(item.Name switch
            {
                "title-hidden" or "title-filtered" => "appearance",
                "sampling-session" => "sampling",
                _ => item.Name
            });
        }
        if (!shell.NavigateByKey(item.Kind)) throw new InvalidOperationException(item.Kind);
        if (item.Kind == "features") return await CaptureFeaturesAsync(item.Name, context);
        bool compare = item.Name is "compare" or "differences" || item.Name.StartsWith("comparison-", StringComparison.Ordinal);
        if (item.Kind == "processes")
        {
            if (item.Name.StartsWith("history", StringComparison.Ordinal))
                return await ProcessHistoryGallery.CaptureAsync(window, context, item.Name, _report);
            var point = _report.Samples[^1];
            var entries = point.TopMemory.Concat(point.TopCpu).Concat(point.TopIo).DistinctBy(p => p.Pid).ToArray();
            if (item.Name == "origins")
                entries = ProcessHistoryGallery.Origins(entries, point.CapturedAtUtc);
            if (item.Name.StartsWith("traffic", StringComparison.Ordinal))
            {
                foreach (var column in shell.Processes.Columns)
                    column.Visible = column.Key is "Network" or "NetworkReceive" or "NetworkSend";
                shell.Processes.SortCommand.Execute("NetworkReceive");
                if (item.Name == "traffic-limited")
                {
                    point = point with { Devices = point.Devices with { Traffic = new(Core.NetworkSource.AdministratorRequired, null) } };
                    entries = entries.Select(p => p with
                    {
                        NetworkBitsPerSec = p.NetworkBitsPerSec,
                        Traffic = new(null, null, p.Traffic?.Role ?? Core.NetworkRole.None)
                    }).ToArray();
                }
            }
            if (item.Name is "properties" or "properties-paused" or "properties-unavailable")
            {
                var entry = (entries.FirstOrDefault() ?? new KeepPC.Core.ProcessLiveEntry(40000, 0, "Studio", "", false, 0, 0, 0, null, 0, 0, 0, 0, 0)) with { StartedAtUtc = point.CapturedAtUtc.AddMinutes(-2), ParentName = "Explorer", ParentPid = 100, ParentAlive = true };
                string? path = item.Name != "properties-unavailable" ? @"C:\Program Files\Example Studio\Application\Studio.exe" : null;
                var profile = path == null ? new ProcessProfile(null, null, null, [], [], false) :
                    new ProcessProfile(path, "Нет", new(null, "Example Software", "Studio Editor", "3.1"),
                        ["Session  ·  PID 80", "Explorer  ·  PID 100"], ["Renderer  ·  PID 40100", "Worker  ·  PID 40200"], true);
                var properties = new Views.ProcessPropertiesWindow(window, entry, profile, point.CapturedAtUtc);
                properties.Readings.Update(point.CapturedAtUtc, path == null ? [] : [entry]);
                if (item.Name == "properties-paused")
                {
                    properties.Hierarchy.IsExpanded = false;
                    properties.Readings.TogglePauseCommand.Execute(null);
                }
                properties.Width = Math.Min(window.Width, properties.Width);
                properties.Height = Math.Min(window.Height, properties.Height);
                properties.Show();
                try
                {
                    await context.SettleAsync();
                    return context.Save(properties, item.Name);
                }
                finally { properties.Close(); }
            }
            if (item.Name == "handles")
            {
                var handles = shell.Processes.Columns.Single(c => c.Key == "Handles");
                shell.Processes.NameWidth = 145;
                handles.Visible = true;
                shell.Processes.Move(handles, shell.Processes.VisibleColumns[0]);
                shell.Processes.SortCommand.Execute("Handles");
            }
            if (item.Name == "flat") shell.Processes.SortCommand.Execute("Memory");
            if (item.Name == "resources")
            {
                foreach (var column in shell.Processes.Columns)
                    column.Visible = column.Key is "Disk" or "Network" or "Gpu" or "Engine";
                shell.Processes.SortCommand.Execute("Network");
            }
            if (item.Name == "older-collector")
                foreach (var column in shell.Processes.Columns)
                    column.Visible = column.Key is "Status" or "Power" or "Trend";
            var details = await Task.Run(() => _details.Read(entries, false, null));
            var page = shell.Processes;
            if (item.Name == "origins")
            {
                page.Labels = new(row => row.Pid == 48000 ? ProcessHistoryGallery.Purpose : null);
                page.Labels.Enable(true);
                await page.Labels.ObserveAsync(_report with { LatestProcesses = entries });
            }
            var windows = entries.Take(2).ToDictionary(e => e.Pid, e => new[] { $"Project.txt – {e.Name}", $"Notes.txt – {e.Name}" });
            page.Display(entries, point, windows.Keys.ToHashSet(), details, windows, missingActivity: item.Name == "older-collector");
            if (item.Name == "traffic-role")
            {
                await context.SettleAsync();
                var view = (Views.ProcessesView)(ViewCapture.Find(window, "ProcessPage") ?? throw new InvalidOperationException("ProcessPage"));
                var entry = entries.FirstOrDefault(e => e.Traffic?.IsRelay == true) ?? entries.FirstOrDefault()
                    ?? new Core.ProcessLiveEntry(40000, 0, "Test", "", false, 0, 0, 0, null, 0, 0, 0, 0, 0);
                var menu = new ContextMenu { PlacementTarget = view };
                view.FillRoleChoices(menu.Items, entry);
                menu.IsOpen = true;
                try
                {
                    await context.SettleAsync();
                    return context.Save(window, menu, new Point(90, 195), item.Name);
                }
                finally { menu.IsOpen = false; page.ResetColumns(); }
            }
            if (item.Name == "expanded" && page.Rows.FirstOrDefault(row => row.Pid != null && row.Group != null)?.Group is { } group)
                page.ExpandCommand.Execute(group);
            if (item.Name == "pinned" || compare)
            {
                page.Grouped = false;
                foreach (var row in page.Rows.Where(r => r.Instance != null).Take(2).ToArray())
                {
                    if (item.Name == "pinned") page.PinCommand.Execute(row);
                    page.MarkCommand.Execute(row);
                }
                page.PinnedOnly = item.Name == "pinned";
            }
            if (compare)
            {
                shell.OpenComparisonCommand.Execute(null);
                page.Comparison.Options.Differences = item.Name == "differences";
                page.Comparison.SettingsOpen = item.Name == "comparison-options";
                if (item.Name == "comparison-network")
                {
                    var metrics = page.Comparison.Options.Rows;
                    foreach (var row in metrics.Where(m => m.Network)) row.Visible = true;
                    foreach (var row in metrics.Where(m => !m.Network)) row.Visible = false;
                    page.Comparison.MetricIndex = metrics.ToList().FindIndex(m => m.Title == "Приём");
                }
                if (item.Name == "differences")
                {
                    page.Comparison.Options.Compact = true;
                    page.Comparison.Options.Graphs = false;
                    page.Comparison.Options.Statistics = false;
                }
                foreach (var sample in _report.Samples.TakeLast(60))
                {
                    var history = sample.TopMemory.Concat(sample.TopCpu).Concat(sample.TopIo).DistinctBy(p => p.Pid).ToArray();
                    page.Display(history, sample, new HashSet<int>(), details);
                }
                if (item.Name == "comparison-waiting") page.Display([], point, new HashSet<int>());
                if (item.Name == "comparison-replace" && page.Editor.Members.Length > 0)
                {
                    page.Display(entries.Where(e => e.Pid != page.Editor.Members[0].Key.Pid).ToArray(), point, new HashSet<int>());
                    page.Editor.Expanded = true;
                    page.Editor.BeginCommand.Execute(page.Editor.Members[0]);
                }
            }
        }
        await context.SettleAsync();
        if (item.Name is "network-leaders" or "network-rates" && dashboard.Network != null)
        {
            var scroll = (ScrollViewer)(ViewCapture.Find(window, "DashboardScroll") ?? throw new InvalidOperationException("DashboardScroll"));
            var details = (Expander)(ViewCapture.Find(window, "TrafficDetails") ?? throw new InvalidOperationException("TrafficDetails"));
            try
            {
                details.IsExpanded = item.Name == "network-rates";
                await context.SettleAsync();
                scroll.ScrollToEnd();
                await context.SettleAsync(preserveScroll: true);
                return context.Save(item.Name);
            }
            finally
            {
                details.IsExpanded = false;
                scroll.ScrollToHome();
            }
        }
        if (item.Name is "leaders" or "cpu-cards" && dashboard.Selected is { } selected)
        {
            var cards = selected.Fields.Cards.Select(field => (Field: field, Visible: dashboard.Visible(field))).ToArray();
            try
            {
                foreach (var card in cards)
                {
                    bool visible = item.Name == "cpu-cards" && card.Field.Key is "load" or "frequency" or "utility" or "processes";
                    if (visible != card.Visible) dashboard.SetCard(card.Field, visible);
                }
                await context.SettleAsync();
                return context.Save(item.Name);
            }
            finally
            {
                foreach (var card in cards) dashboard.SetCard(card.Field, card.Visible);
            }
        }
        if (item.Name == "sample-hint")
        {
            var button = ViewCapture.Find(window, "LeaderHeading") ?? throw new InvalidOperationException("LeaderHeading");
            var tip = (System.Windows.Controls.ToolTip)button.ToolTip;
            button.BringIntoView();
            await context.SettleAsync();
            tip.PlacementTarget = button;
            tip.IsOpen = true;
            try
            {
                await context.SettleAsync();
                return context.Save(window, tip, button.TranslatePoint(new Point(button.ActualWidth - tip.ActualWidth, -tip.ActualHeight), window), item.Name);
            }
            finally { tip.IsOpen = false; }
        }
        if (item.Name is "hover" or "cpu-hover" or "cpu-activity" && ViewCapture.Find(window, "Graph") is TraceGraph graph)
        {
            var position = new Point(graph.ActualWidth * (item.Name == "cpu-hover" ? 0.31 : 0.25), graph.ActualHeight * 0.36);
            var tip = graph.ShowReading(position) ?? throw new InvalidOperationException("Нет замера под курсором.");
            try
            {
                if (tip.Content is CpuReadingTip cpuTip)
                    cpuTip.ShowActivity(item.Name == "cpu-activity"
                        ? new("При наведении · 15:30:59 · 1 с", new("Studio", 40000, 127.6), new("Browser", 40004, 35.2), new("System", 4, 9.4))
                        : ProcessorActivity.NeedsAdministrator);
                await context.SettleAsync();
                var origin = graph.TranslatePoint(new Point(tip.HorizontalOffset, tip.VerticalOffset), window);
                origin.X = Math.Max(0, Math.Min(origin.X, window.ActualWidth - tip.ActualWidth - 8));
                return context.Save(window, tip, origin, item.Name);
            }
            finally { graph.CloseReading(); }
        }
        if (item.Name is "columns" or "cards" or "resource-list" or "resource-item" or "leaders-menu" or "cpu-menu")
        {
            string target = item.Name switch
            {
                "resource-item" => "ResourceRows",
                "columns" => "Headers",
                "cards" => "Cards",
                "leaders-menu" => "LeaderHeader",
                "cpu-menu" => "Graph",
                _ => "ResourceList"
            };
            var header = ViewCapture.Find(window, target) ?? throw new InvalidOperationException(target);
            if (header is System.Windows.Controls.ListBox list)
            {
                var row = dashboard.Rows.FirstOrDefault(r => r.Subtitle != null) ?? dashboard.Rows[0];
                list.ScrollIntoView(row);
                list.UpdateLayout();
                header = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(row);
            }
            var menu = header.ContextMenu!;
            if (header is TraceGraph menuGraph)
            {
                var dashboardPage = (Views.DashboardView)(ViewCapture.Find(window, "DashboardPage")
                    ?? throw new InvalidOperationException("DashboardPage"));
                dashboardPage.PrepareGraphMenu(menuGraph, new Point(menuGraph.ActualWidth * 0.3, menuGraph.ActualHeight * 0.5));
                if (!menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled && item.Header is string title &&
                    title.StartsWith("Все процессы в ", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Не найден переход к процессам из графика.");
            }
            menu.PlacementTarget = header;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
            try
            {
                await context.SettleAsync();
                var left = Math.Clamp(window.ActualWidth - menu.ActualWidth - 10, 0, 95);
                var menuShot = context.Save(window, menu, new Point(left, 116), item.Name);
                if (item.Name == "leaders-menu")
                {
                    var original = shell.Preferences.LeaderCount;
                    var choices = (MenuItem)menu.Items[0];
                    var next = shell.Preferences.LeaderCounts.First(value => value != original);
                    var option = choices.Items.Cast<MenuItem>().Single(choice =>
                        System.Windows.Automation.AutomationProperties.GetName(choice) == next.ToString());
                    try
                    {
                        option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        if (shell.Preferences.LeaderCount != next) throw new InvalidOperationException("Не изменилось число процессов.");
                    }
                    finally { shell.Preferences.LeaderCount = original; }
                }
                return menuShot;
            }
            finally { menu.IsOpen = false; }
        }
        var shot = context.Save(item.Name);
        if (item.Name == "origins") shell.Processes.Labels.Enable(false);
        if (item.Name == "expanded" && shell.Processes.Rows.FirstOrDefault(row => row.Expanded)?.Group is { } expanded)
            shell.Processes.ExpandCommand.Execute(expanded);
        if (item.Name == "pinned" || compare)
        {
            var page = shell.Processes;
            page.Comparison.SettingsOpen = false;
            page.Comparison.Options.ResetCommand.Execute(null);
            if (item.Name == "comparison-network") page.Comparison.MetricIndex = 0;
            page.ClearComparisonCommand.Execute(null);
            page.PinnedOnly = false;
            foreach (var row in page.Rows.Where(row => row.Pinned).ToArray()) page.PinCommand.Execute(row);
            page.Grouped = true;
        }
        if (item.Name is "handles" or "traffic" or "traffic-limited") shell.Processes.ResetColumns();
        if (item.Name is "resources" or "older-collector")
            foreach (var column in shell.Processes.Columns) column.Visible = column.DefaultVisible;
        if (item.Name == "flat") shell.Processes.SortCommand.Execute("Name");
        return shot;
    }

    private async Task<GalleryShot> CaptureFeaturesAsync(string name, GalleryContext context)
    {
        if (shell.Selected?.Content is not FeatureGuideViewModel guide)
            throw new InvalidOperationException("features");
        guide.ClearFiltersCommand.Execute(null);
        if (name == "navigation")
        {
            var collapsed = shell.IsNavCollapsed;
            try
            {
                shell.IsNavCollapsed = false;
                await context.SettleAsync();
                return context.Save(name);
            }
            finally { shell.IsNavCollapsed = collapsed; }
        }
        if (name == "features-search") guide.Query = "ОЗУ";
        if (name == "features-empty") guide.Query = "несуществующая функция";
        await context.SettleAsync();
        if (name is "features-selected" or "features-release")
        {
            var categories = (ListBox)(ViewCapture.Find(window, "GuideCategories")
                ?? throw new InvalidOperationException("GuideCategories"));
            var first = (ListBoxItem)categories.ItemContainerGenerator.ContainerFromIndex(0);
            Rect Bounds() => new(first.TranslatePoint(default, window), first.RenderSize);
            var before = Bounds();
            if (name == "features-selected") guide.SelectedCategory = guide.Categories[0];
            else guide.SelectedRelease = guide.ReleaseFilters[^1];
            await context.SettleAsync(preserveScroll: true);
            if ((name == "features-selected" && !first.IsSelected) || Bounds() != before)
                throw new InvalidOperationException("При выборе категории изменилась геометрия плитки.");
            return context.Save(name);
        }
        if (name == "features-try")
        {
            guide.NextSuggestionCommand.Execute(null);
            try
            {
                var panel = ViewCapture.Find(window, "TryPanel") ?? throw new InvalidOperationException("TryPanel");
                await context.SettleAsync();
                var instruction = (Expander)(ViewCapture.Find(panel, "InstructionExpander")
                    ?? throw new InvalidOperationException("InstructionExpander"));
                instruction.IsExpanded = true;
                await context.SettleAsync();
                panel.BringIntoView();
                await context.SettleAsync(preserveScroll: true);
                var shot = context.Save(name);
                var position = panel.TranslatePoint(default, window);
                instruction.IsExpanded = false;
                await context.SettleAsync(preserveScroll: true);
                if (position != panel.TranslatePoint(default, window))
                    throw new InvalidOperationException("При сворачивании совета сдвинулись кнопки навигации.");
                return shot;
            }
            finally { guide.PreviousSuggestionCommand.Execute(null); }
        }
        if (name == "features-settings")
        {
            guide.Query = "Интервал и глубина";
            var action = guide.Results.SelectMany(group => group.Cards).Single(card => card.Id == "sampling").Action!;
            guide.NavigateCommand.Execute(action);
            if (shell.Selected?.Key != "settings" || shell.Preferences.Sections.Selected?.Key != "sampling")
                throw new InvalidOperationException(action.Label);
            await context.SettleAsync(preserveScroll: true);
        }
        return context.Save(name);
    }
}
