using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class PreferencesViewModel : ShellPreferencesBase
{
    public const string ScaleKey = "fontScale";
    public const string DefaultTheme = KeepPC.Wpf.Themes.KeepPcTheme.Key;
    public ThemePacksViewModel? ThemePacks { get; }
    public ThemeSelectionViewModel Themes { get; }
    public TitleThemes TitleThemes { get; }
    [ObservableProperty] private bool _showTitleThemes;
    public UpdatePreferences? Updates { get; }
    internal SettingsSection? GuideSectionToFocus { get; set; }
    public SettingsSectionList Sections { get; } = new(
        new("appearance", "Вид", PackIconLucideKind.Palette, "тема темы оформление каталог пакеты zip цвет шрифт масштаб заголовки кнопки заголовок"),
        new("window", "Окно", PackIconLucideKind.AppWindow, "поверх закрепить положение меню навигация запуск администратор права ядра"),
        new("sampling", "Сбор данных", PackIconLucideKind.Timer, "период частота интервал замеры нагрузка история диагностика фон процессы распознавание проект командная строка"),
        new("updates", "Версии", PackIconLucideKind.Download, "обновления версия загрузка GitHub CLI"),
        new("monitor", "Монитор", PackIconLucideKind.Activity, "графики процессы предупреждения ресурсы процессор сетка L3 ядра цвет"));
    public IReadOnlyList<int> Periods { get; } = [1, 2, 5, 10];
    public IReadOnlyList<int> Retentions { get; } = [5, 15, 30, 60];
    [ObservableProperty] private int _periodSeconds;
    [ObservableProperty] private int _retentionMinutes;
    [ObservableProperty] private bool _wholeSession;
    [ObservableProperty] private bool _recordArchive = true;
    [ObservableProperty] private bool _recognizeLaunches;
    [ObservableProperty] private bool _pinned;
    [ObservableProperty] private bool _collapsed;
    [ObservableProperty] private bool _rememberPosition;
    [ObservableProperty] private bool _startElevated;
    public bool IsAdministrator { get; internal set; } = AdministratorStart.IsElevated;
    internal event EventHandler? AdministratorRestartRequested;

    [RelayCommand]
    private void RestartAsAdministrator() => AdministratorRestartRequested?.Invoke(this, EventArgs.Empty);
    [ObservableProperty] private bool _miniCharts;
    [ObservableProperty] private CpuGridTintMode _cpuGridTintMode;
    [ObservableProperty] private CpuGridTintStrength _cpuGridTintStrength;
    public IReadOnlyList<CpuGridTintOption> CpuGridTintModes { get; } = CpuGridTintOption.Create();
    public IReadOnlyList<KeyValuePair<CpuGridTintStrength, string>> CpuGridTintStrengths { get; } =
    [
        new(CpuGridTintStrength.Weak, "Слабая"),
        new(CpuGridTintStrength.Moderate, "Умеренная"),
        new(CpuGridTintStrength.Strong, "Сильная")
    ];
    private DashboardViewModel? _cpuDashboard;
    private IReadOnlyList<CoreAffinity>? _cpuCores;
    public IReadOnlyList<int> LeaderCounts { get; } = [1, 3, 5, 10];
    [ObservableProperty] private int _leaderCount;
    [ObservableProperty] private bool _leaderPid;
    [ObservableProperty] private bool _denseLeaders;
    [ObservableProperty] private bool _showLeaders;
    [ObservableProperty] private bool _showHints;
    [ObservableProperty] private bool _showTimeline;
    [ObservableProperty] private bool _compactProcesses;

    [ObservableProperty] private bool _backgroundDiagnostics;
    private readonly Dictionary<string, List<Action>> _resets = new(StringComparer.Ordinal);

    public PreferencesViewModel(ISettingsStore settings, ThemeSelectionViewModel themes, UpdatePreferences? updates = null,
        ThemePacksViewModel? themePacks = null)
        : base(settings, new ShellPreferencesKeys("headers", "notifications", ScaleKey))
    {
        Themes = themes;
        TitleThemes = new(themes, settings);
        ThemePacks = themePacks;
        Updates = updates;
        _resets.Add("updates", [() => Updates?.Reset()]);
        _resets.Add("appearance", [() => Themes.Select(DefaultTheme),
            () => FontScale = FontScaleManager.DefaultScale, () => ShowPageHeader = true, TitleThemes.Reset]);
        Bind("appearance", "showTitleThemes", true, nameof(ShowTitleThemes), () => ShowTitleThemes, v => ShowTitleThemes = v);
        Bind("sampling", "seconds", 1, nameof(PeriodSeconds), () => PeriodSeconds, v => PeriodSeconds = v, Periods);
        Bind("sampling", "minutes", 15, nameof(RetentionMinutes), () => RetentionMinutes, v => RetentionMinutes = v, Retentions);
        Bind("sampling", "wholeSession", false, nameof(WholeSession), () => WholeSession, v => WholeSession = v);
        Bind("sampling", "archive", true, nameof(RecordArchive), () => RecordArchive, v => RecordArchive = v);
        Bind("sampling", "recognizeLaunches", false, nameof(RecognizeLaunches), () => RecognizeLaunches, v => RecognizeLaunches = v);
        Bind("sampling", "diagnostics", false, nameof(BackgroundDiagnostics), () => BackgroundDiagnostics, v => BackgroundDiagnostics = v);
        Bind("window", "pinned", false, nameof(Pinned), () => Pinned, v => Pinned = v);
        Bind("window", "collapsed", true, nameof(Collapsed), () => Collapsed, v => Collapsed = v);
        Bind("window", "remember", true, nameof(RememberPosition), () => RememberPosition, v => RememberPosition = v);
        Bind("window", "startElevated", false, nameof(StartElevated), () => StartElevated, v => StartElevated = v);
        Bind("monitor", "miniCharts", true, nameof(MiniCharts), () => MiniCharts, v => MiniCharts = v);
        Bind("monitor", "cpuGridTintMode", (int)CpuGridTintMode.Auto, nameof(CpuGridTintMode),
            () => (int)CpuGridTintMode, v => CpuGridTintMode = (CpuGridTintMode)v,
            CpuGridTintModes.Select(option => (int)option.Mode).ToArray());
        Bind("monitor", "cpuGridTintStrength", 0, nameof(CpuGridTintStrength),
            () => (int)CpuGridTintStrength - 1, v => CpuGridTintStrength = (CpuGridTintStrength)(v + 1),
            CpuGridTintStrengths.Select(option => (int)option.Key - 1).ToArray());
        UpdateCpuGridAvailability(null);
        Bind("monitor", "leaders", true, nameof(ShowLeaders), () => ShowLeaders, v => ShowLeaders = v);
        Bind("monitor", "leaderCount", 3, nameof(LeaderCount), () => LeaderCount, v => LeaderCount = v, LeaderCounts);
        Bind("monitor", "leaderPid", true, nameof(LeaderPid), () => LeaderPid, v => LeaderPid = v);
        Bind("monitor", "denseLeaders", false, nameof(DenseLeaders), () => DenseLeaders, v => DenseLeaders = v);
        Bind("monitor", "timeline", true, nameof(ShowTimeline), () => ShowTimeline, v => ShowTimeline = v);
        Bind("monitor", "compactProcesses", false, nameof(CompactProcesses), () => CompactProcesses, v => CompactProcesses = v);
        Bind("monitor", "hints", true, nameof(ShowHints), () => ShowHints, v => ShowHints = v);
        if (!Sections.Items.Select(section => section.Key).ToHashSet(StringComparer.Ordinal).SetEquals(_resets.Keys))
            throw new InvalidOperationException("Для каждого раздела настроек нужен план сброса.");

        Sections.Restore(settings.GetStringValue("wpf.settings.section"));
        Sections.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Sections.SelectedPath))
                settings.SetValue("wpf.settings.section", Sections.SelectedPath);
        };
    }

    internal void ObserveCpuDashboard(DashboardViewModel? dashboard)
    {
        if (ReferenceEquals(_cpuDashboard, dashboard)) return;
        if (_cpuDashboard != null)
            PropertyChangedEventManager.RemoveHandler(_cpuDashboard, RefreshCpuGridAvailability, nameof(DashboardViewModel.Report));
        _cpuDashboard = dashboard;
        if (dashboard != null)
            PropertyChangedEventManager.AddHandler(dashboard, RefreshCpuGridAvailability, nameof(DashboardViewModel.Report));
        RefreshCpuGridAvailability();
    }

    private void RefreshCpuGridAvailability(object? sender, PropertyChangedEventArgs args) => RefreshCpuGridAvailability();

    private void RefreshCpuGridAvailability()
    {
        var cores = _cpuDashboard?.Report?.Samples is { Count: > 0 } samples ? samples[^1].Cpu.Topology?.Groups : null;
        if (!ReferenceEquals(_cpuCores, cores)) UpdateCpuGridAvailability(cores);
    }

    private void UpdateCpuGridAvailability(IReadOnlyList<CoreAffinity>? cores)
    {
        _cpuCores = cores;
        foreach (var option in CpuGridTintModes)
            option.UnavailableReason = CpuGridTintOption.Reason(cores ?? [], option.Mode);
    }

    private void Bind(string section, string name, bool fallback, string property, Func<bool> read, Action<bool> set)
    {
        string key = $"wpf.{section}.{name}";
        set(LoadBool(key, fallback));
        Register(section, property, () => PersistBool(key, read()), () => set(fallback));
    }

    private void Bind(string section, string name, int fallback, string property, Func<int> read, Action<int> set, IReadOnlyList<int> choices)
    {
        string key = $"wpf.{section}.{name}";
        int saved = Settings.GetInt(key, fallback);
        set(choices.Contains(saved) ? saved : fallback);
        Register(section, property, () => Settings.SetInt(key, read()), () => set(fallback));
    }

    private void Register(string section, string property, Action save, Action reset)
    {
        if (!_resets.TryGetValue(section, out var fields))
            _resets.Add(section, fields = []);
        fields.Add(reset);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == property) save();
        };
    }

    [RelayCommand]
    private void ResetSection(string section)
    {
        foreach (var reset in _resets[section]) reset();
    }
}
