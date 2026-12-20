using CommunityToolkit.Mvvm.ComponentModel;
using KeepPC.Monitor;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class ResourceRow : ObservableObject
{
    internal ResourceRow(Metric metric, string identity, ISettingsStore? store)
    {
        Identity = identity;
        Metric = metric;
        Fields = new(metric);
        _store = store;
        _prefix = "wpf.resource." + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(identity));
        _miniOverride = store?.GetInt(_prefix + ".mini", -1) switch { 0 => false, 1 => true, _ => null };
        _showValue = store?.GetBool(_prefix + ".value", true) ?? true;
        _showSubtitle = store?.GetBool(_prefix + ".subtitle", metric.Subtitle != null) ?? metric.Subtitle != null;
        var mode = store?.GetStringValue(_prefix + ".plot");
        ModeIndex = Math.Max(0, Fields.Modes.FindIndex(m => m.Key == mode));
        if (metric.Kind == ResourceKind.Graphics)
        {
            GraphicsOptions = Fields.Modes.Where(m => m.Key.StartsWith("engine", StringComparison.Ordinal))
                .Concat(Fields.Modes.Where(m => m.Key is "dedicated" or "shared")).ToArray();
            GraphicsPlots = GraphicsOptions.Where(m => store?.GetBool(_prefix + ".gpu." + m.Key, true) != false)
                .Select(m => new GraphicsPlot(m)).ToArray();
        }
        _miniMode = FindMode(store?.GetStringValue(_prefix + ".mode"));
    }
    internal PlotMode[] GraphicsOptions { get; } = [];
    internal GraphicsPlot[] GraphicsPlots { get; private set; } = [];

    internal bool SetGraphics(PlotMode mode, bool visible)
    {
        if (!Array.Exists(GraphicsOptions, option => ReferenceEquals(option, mode))) return false;
        var enabled = GraphicsPlots.Select(p => p.Mode).ToHashSet();
        if (visible == enabled.Contains(mode)) return false;
        if (visible) enabled.Add(mode);
        else enabled.Remove(mode);
        _store?.SetBool(_prefix + ".gpu." + mode.Key, visible);
        GraphicsPlots = GraphicsOptions.Where(enabled.Contains).Select(m => new GraphicsPlot(m)).ToArray();
        return true;
    }

    private readonly ISettingsStore? _store;
    private readonly string _prefix;
    private PlotMode _miniMode;
    [ObservableProperty] private bool? _miniOverride;
    [ObservableProperty] private bool _showValue;
    [ObservableProperty] private bool _showSubtitle;
    [ObservableProperty] private ChartSeries? _miniChart;
    public string? DeviceLabel => Metric.IsExternalNetwork ? "Внешняя" : Metric.Subtitle ?? Metric.AdapterName;
    public string ShortTitle => Metric.IsExternalNetwork ? "Сеть" : Title;
    public string MiniKey => _miniMode.Key;
    internal string Identity { get; }
    partial void OnMiniOverrideChanged(bool? value) => _store?.SetInt(_prefix + ".mini", value == null ? -1 : value.Value ? 1 : 0);
    partial void OnShowValueChanged(bool value) => _store?.SetBool(_prefix + ".value", value);
    partial void OnShowSubtitleChanged(bool value) => _store?.SetBool(_prefix + ".subtitle", value);

    private PlotMode FindMode(string? key) => Fields.Modes.FirstOrDefault(m => !m.Split && m.Key == key)
        ?? Fields.Modes.First(m => m.Overview);

    internal void SetMiniMode(string key)
    {
        _miniMode = FindMode(key);
        _store?.SetValue(_prefix + ".mode", MiniKey);
    }

    internal string Reading(HistoryPoint point) => _miniMode.Overview ? Metric.Value(point) :
        $"{_miniMode.Title} · {_miniMode.Format(_miniMode.Read(point))}";

    internal ChartSeries Plot(HistoryPoint[] points, PlotMode mode, int cursor, ChartSeries? previous)
    {
        var values = ChartValues.Project(points, mode.Read, previous?.Values);
        var limit = points.Length > 0 ? mode.Limit?.Invoke(points[cursor >= 0 ? cursor : points.Length - 1]) : null;
        var peak = values.Max();
        return new(Metric.Send != null && mode.Read == Metric.Send ? Themes.ChartPalette.Send : Metric.BrushKey,
            values, [], ChartSeries.UpperBound(peak, limit), cursor)
        {
            SpeedMark = Metric.Send == null ? null : ChartSeries.ReferenceSpeed(peak),
            Limit = limit is > 0 and < double.PositiveInfinity ? limit : null,
            Timestamp = i => points[i].CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss"),
            BreakBefore = i => points[i].StartsCollectorRun || (i > 0 && points[i - 1].SourceSessionId != points[i].SourceSessionId),
            Label = i => $"{mode.Title}   {mode.Format(values[i])}"
        };
    }
    internal string MenuTitle => Metric.AdapterName ??
        (Subtitle == null ? Title : $"{Title}   ·   {Subtitle}");
    internal ResourceFields Fields { get; }
    internal void SavePlot() => _store?.SetValue(_prefix + ".plot", Mode.Key);
    internal int ModeIndex { get; set; }
    internal PlotMode Mode => Fields.Modes[ModeIndex];
    internal Metric Metric { get; }
    public string Title => Metric.Title;
    public string? Subtitle => Metric.Subtitle;
    [ObservableProperty] private string _value = "–";
    [ObservableProperty] private ChartSeries? _chart;

    internal bool HasTemperature { get; private set; }

    internal void Update(HistoryPoint[] points)
    {
        if (!HasTemperature && Fields.Modes.Find(m => m.Key == "temperature") is { } sensor)
        {
            int common = (Chart?.Values as ChartValues)?.Overlap(points) ?? 0;
            for (int i = common; i < points.Length && !HasTemperature; i++) HasTemperature = sensor.Read(points[i]).HasValue;
        }
        var values = ChartValues.Project(points, Metric.Read, Chart?.Values);
        var sent = Metric.Send == null ? null : ChartValues.Project(points, Metric.Send, Chart?.Secondary);
        double peak = sent == null ? 100 : Math.Max(values.Max() ?? 0, sent.Max() ?? 0);
        double maximum = ChartSeries.UpperBound(peak, null);
        Chart = new(Metric.BrushKey, values, sent is null ? [] : sent, maximum, -1)
        {
            Limit = sent == null ? 100 : null,
            SpeedMark = sent == null ? null : ChartSeries.ReferenceSpeed(peak),
            Timestamp = i => points[i].CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss"),
            BreakBefore = i => points[i].StartsCollectorRun || (i > 0 && points[i - 1].SourceSessionId != points[i].SourceSessionId),
            Label = i => sent == null
                ? $"{Title}   {Metric.Value(points[i])}"
                : $"Приём {Metric.Speed(values[i])}   Отправка {Metric.Speed(sent[i])}"
        };
        MiniChart = _miniMode.Overview ? Chart : Plot(points, _miniMode, -1, MiniChart);
    }
}
