using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class ComparisonMetric(string key, string title, bool visible) : ObservableObject
{
    public PackIconLucideKind Icon { get; } = key switch
    {
        "cpu" => PackIconLucideKind.Cpu,
        "memory" => PackIconLucideKind.MemoryStick,
        "read" => PackIconLucideKind.ArrowDownToLine,
        "write" => PackIconLucideKind.ArrowUpFromLine,
        "gpu" => PackIconLucideKind.Gpu,
        "handles" => PackIconLucideKind.Cable,
        "threads" => PackIconLucideKind.Network,
        "private" => PackIconLucideKind.Lock,
        "network" => PackIconLucideKind.ArrowUpDown,
        "networkReceive" => PackIconLucideKind.ArrowDown,
        "networkSend" => PackIconLucideKind.ArrowUp,
        _ => PackIconLucideKind.Activity
    };

    public string Title { get; } = title;
    internal static bool IsNetwork(string key) => key is "network" or "networkReceive" or "networkSend";
    internal bool Network { get; } = IsNetwork(key);
    [ObservableProperty] private bool _visible = visible;
    [ObservableProperty] private bool _canToggle = true;
}

public sealed partial class ComparisonOptions : ObservableObject
{
    private const string Prefix = "wpf.comparison.";
    private readonly ISettingsStore? _store;
    private readonly Action _refresh;
    [ObservableProperty] private bool _graphs;
    partial void OnGraphsChanged(bool value) => Save(nameof(Graphs), value);
    [ObservableProperty] private bool _statistics;
    partial void OnStatisticsChanged(bool value) => Save(nameof(Statistics), value);
    [ObservableProperty] private bool _bars;
    partial void OnBarsChanged(bool value) => Save(nameof(Bars), value);
    [ObservableProperty] private bool _highlight;
    partial void OnHighlightChanged(bool value) => Save(nameof(Highlight), value);
    [ObservableProperty] private bool _compact;
    partial void OnCompactChanged(bool value) => Save(nameof(Compact), value);
    [ObservableProperty] private bool _differences;
    partial void OnDifferencesChanged(bool value) => Save(nameof(Differences), value);
    private int _seconds = 60;
    public IReadOnlyList<int> Durations { get; } = [15, 30, 60];
    public int Seconds
    {
        get => _seconds;
        set
        {
            if (!Durations.Contains(value) || !SetProperty(ref _seconds, value)) return;
            _store?.SetInt(Prefix + nameof(Seconds), value);
            _refresh();
        }
    }

    public IReadOnlyList<ComparisonMetric> Rows { get; }
    public double RowHeight => Compact ? 26 : 32;
    public bool ShowTrend => Graphs || Statistics;

    private void Save(string key, bool value)
    {
        _store?.SetBool(Prefix + key, value);
        OnPropertyChanged(nameof(RowHeight));
        OnPropertyChanged(nameof(ShowTrend));
        _refresh();
    }

    internal ComparisonOptions(ISettingsStore? store, IReadOnlyList<(string Key, string Title)> metrics, Action refresh)
    {
        _store = store;
        _refresh = refresh;
        bool Read(string name, bool fallback = true) => store?.GetBool(Prefix + name, fallback) ?? fallback;
        _graphs = Read(nameof(Graphs));
        _statistics = Read(nameof(Statistics));
        _bars = Read(nameof(Bars));
        _highlight = Read(nameof(Highlight));
        _compact = Read(nameof(Compact), false);
        _differences = Read(nameof(Differences), false);
        int seconds = store?.GetInt(Prefix + nameof(Seconds), 60) ?? 60;
        if (Durations.Contains(seconds)) _seconds = seconds;
        Rows = metrics.Select(m => new ComparisonMetric(m.Key, m.Title, Read(m.Key, !ComparisonMetric.IsNetwork(m.Key)))).ToArray();
        if (!Rows.Any(r => r.Visible)) Rows[0].Visible = true;
        UpdateChoices();
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            string key = metrics[i].Key;
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(ComparisonMetric.Visible)) return;
                if (!Rows.Any(r => r.Visible)) { row.Visible = true; return; }
                UpdateChoices();
                Save(key, row.Visible);
            };
        }
    }

    private void UpdateChoices()
    {
        bool multiple = Rows.Count(row => row.Visible) > 1;
        foreach (var row in Rows) row.CanToggle = multiple || !row.Visible;
    }

    [RelayCommand]
    private void Reset()
    {
        Graphs = Statistics = Bars = Highlight = true;
        Compact = Differences = false;
        Seconds = 60;
        foreach (var row in Rows) row.Visible = !row.Network;
    }
}
