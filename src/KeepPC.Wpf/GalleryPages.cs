using KeepShell.Automation;

namespace KeepPC.Wpf;

internal static class GalleryPages
{
    internal static bool IsCpuCard(ResourceField field) => field.Key is "load" or "frequency" or "utility" or "processes";

    internal static IReadOnlyList<GalleryCase> StandardCases { get; } =
    [
        new("monitor", "waiting"), new("monitor", "overview"), new("monitor", "cpu-cards"), new("monitor", "sample-hint"), new("monitor", "leaders"), new("monitor", "network"),
        new("monitor", "network-leaders"), new("monitor", "network-rates"), new("monitor", "network-compact"), new("monitor", "network-limited"),
        new("monitor", "traffic-hint"),
        new("monitor", "total"), new("monitor", "graphics"), new("monitor", "disk"),
        new("sensors", "sensors"), new("sensors", "sensors-all"), new("sensors", "sensors-empty"),
        new("sensors", "sensors-device"), new("sensors", "sensors-temperatures"),
        new("sensors", "sensors-stats"),
        new("processes", "traffic"), new("processes", "traffic-role"), new("processes", "traffic-limited"), new("processes", "window-menu"),
        new("processes", "history"), new("processes", "history-moment"), new("processes", "history-group"),
        new("processes", "history-archive"),
        new("processes", "history-usage"), new("processes", "history-clear"), new("processes", "history-picker"), new("processes", "history-family"), new("processes", "origins"),
        new("monitor", "leaders-menu"), new("monitor", "cpu-activity"), new("monitor", "cpu-menu"),
        new("monitor", "resource-list"), new("monitor", "resource-item"), new("monitor", "memory"), new("monitor", "cards"), new("monitor", "hover"), new("monitor", "cpu-hover"),
        new("monitor", "offline"), new("processes", "properties"), new("processes", "properties-paused"), new("processes", "properties-unavailable"), new("processes", "compact"), new("processes", "processes"), new("processes", "expanded"), new("processes", "flat"), new("processes", "columns"), new("processes", "resources"), new("processes", "older-collector"), new("processes", "handles"), new("processes", "pinned"), new("processes", "compare"), new("processes", "comparison-network"), new("processes", "comparison-replace"), new("processes", "comparison-waiting"), new("processes", "differences"), new("processes", "comparison-options"), new("comparison", "empty-comparison"), new("settings", "appearance"),
        new("settings", "title-filtered"), new("settings", "title-hidden"), new("settings", "window"),
        new("settings", "updates"), new("settings", "sampling"), new("settings", "sampling-session"), new("settings", "monitor"), new("logs", "logs"), new("diagnostics", "diagnostics"), new("about", "about"),
        new("about", "release-history"),
        new("features", "features"), new("features", "navigation"), new("features", "features-try"), new("features", "features-search"),
        new("features", "features-selected"), new("features", "features-release"), new("features", "features-empty"), new("features", "features-settings"),
        new("monitor", "update-pill"), new("monitor", "update-dialog"), new("monitor", "update-ready"), new("monitor", "update-error")
    ];

    // Opening the online theme catalog requires an explicit request.
    private static readonly Dictionary<string, GalleryCase> All = StandardCases.Append(new("settings", "theme-catalog"))
        .ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> Resolve(IReadOnlyList<string> requested, ICollection<string> unknown)
    {
        var names = new List<string>();
        foreach (string key in requested.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (All.TryGetValue(key, out var item)) names.Add(item.Name);
            else unknown.Add(key);
        }
        return names.Count > 0 ? names : StandardCases.Select(item => item.Name).ToArray();
    }

    internal static GalleryCase Get(string name) => All[name];
}
