using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Automation;

namespace KeepPC.Wpf;

internal sealed class MonitorGallery(MainWindow window, MonitorShellViewModel shell, string input) : IGalleryHost
{
    private readonly HistoryReport _report = JsonSerializer.Deserialize<HistoryReport>(File.ReadAllText(input),
        new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } })
        ?? throw new InvalidDataException("Нет данных истории.");

    public string AppName => "KeepPC";
    public string AppVersion => typeof(App).Assembly.GetName().Version!.ToString();
    public Window Window => window;
    public IReadOnlyList<GalleryCase> Cases { get; } =
    [
        new("monitor", "waiting"), new("monitor", "overview"), new("monitor", "network"),
        new("monitor", "total"), new("monitor", "graphics"), new("monitor", "disk"),
        new("monitor", "offline"), new("processes", "processes"), new("processes", "flat"), new("settings", "appearance"), new("settings", "window"),
        new("settings", "sampling"), new("settings", "monitor"), new("logs", "logs"), new("diagnostics", "diagnostics"), new("about", "about")
    ];

    public async Task<GalleryShot> CaptureAsync(GalleryCase item, GalleryContext context)
    {
        shell.NavigateByKey("monitor");
        var dashboard = shell.Dashboard;
        dashboard.Reset();
        if (item.Name != "waiting") dashboard.Display(_report);
        switch (item.Name)
        {
            case "total": dashboard.ToggleProcessorsCommand.Execute(null); break;
            case "graphics": dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.BrushKey == "Chart.Graphics"); break;
            case "disk": dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.BrushKey == "Chart.Disk"); break;
            case "network":
                dashboard.Selected = dashboard.Rows.FirstOrDefault(r => r.Metric.Send != null) ?? dashboard.Selected;
                dashboard.Seek(dashboard.LastIndex / 2);
                break;
            case "offline": dashboard.ShowError("Нет связи со сборщиком. Повторяем подключение…"); break;
        }
        if (item.Kind == "settings") shell.Preferences.Sections.Restore(item.Name);
        if (!shell.NavigateByKey(item.Kind)) throw new InvalidOperationException(item.Kind);
        if (item.Kind == "processes")
        {
            var point = _report.Samples[^1];
            var entries = point.TopMemory.Concat(point.TopCpu).Concat(point.TopIo).DistinctBy(p => p.Pid).ToArray();
            shell.Processes.Grouped = item.Name == "processes";
            if (!shell.Processes.Grouped) shell.Processes.SortCommand.Execute("Memory");
            shell.Processes.Display(entries, point.CapturedAtUtc, entries.Take(2).Select(p => p.Pid).ToHashSet());
        }
        await context.SettleAsync();
        var shot = context.Save(item.Name);
        if (item.Name == "flat") shell.Processes.SortCommand.Execute("Name");
        return shot;
    }
}
