using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class PreferencesViewModel : ShellPreferencesBase
{
    public const string ScaleKey = "fontScale";
    public const string DefaultTheme = KeepPC.Wpf.Themes.KeepPcTheme.Key;
    public ThemeSelectionViewModel Themes { get; }
    public SettingsSectionList Sections { get; } = new(
        new("appearance", "Вид", PackIconLucideKind.Palette, "тема цвет шрифт масштаб заголовки"),
        new("window", "Окно", PackIconLucideKind.AppWindow, "поверх закрепить положение меню навигация"),
        new("sampling", "Сбор данных", PackIconLucideKind.Timer, "период частота интервал замеры нагрузка история"),
        new("monitor", "Монитор", PackIconLucideKind.Activity, "графики процессы предупреждения ресурсы"));
    public IReadOnlyList<int> Periods { get; } = [1, 2, 5, 10];
    public IReadOnlyList<int> Retentions { get; } = [5, 15, 30, 60];
    [ObservableProperty] private int _periodSeconds;
    [ObservableProperty] private int _retentionMinutes;
    [ObservableProperty] private bool _pinned;
    [ObservableProperty] private bool _collapsed;
    [ObservableProperty] private bool _rememberPosition;
    [ObservableProperty] private bool _miniCharts;
    [ObservableProperty] private bool _showLeaders;
    [ObservableProperty] private bool _showHints;
    [ObservableProperty] private bool _showTimeline;
    [ObservableProperty] private bool _compactProcesses;

    public PreferencesViewModel(ISettingsStore settings, ThemeSelectionViewModel themes)
        : base(settings, new ShellPreferencesKeys("headers", "notifications", ScaleKey))
    {
        Themes = themes;
        var period = settings.GetInt("wpf.sampling.seconds", 1);
        var retention = settings.GetInt("wpf.sampling.minutes", 15);
        _periodSeconds = Periods.Contains(period) ? period : 1;
        _retentionMinutes = Retentions.Contains(retention) ? retention : 15;
        _pinned = LoadBool("wpf.window.pinned");
        _collapsed = LoadBool("wpf.window.collapsed", true);
        _rememberPosition = LoadBool("wpf.window.remember", true);
        _miniCharts = LoadBool("wpf.monitor.miniCharts", true);
        _showLeaders = LoadBool("wpf.monitor.leaders", true);
        _showTimeline = LoadBool("wpf.monitor.timeline", true);
        _compactProcesses = LoadBool("wpf.monitor.compactProcesses");
        _showHints = LoadBool("wpf.monitor.hints", true);
        Sections.Restore(settings.GetStringValue("wpf.settings.section"));
        Sections.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Sections.SelectedPath))
                settings.SetValue("wpf.settings.section", Sections.SelectedPath);
        };
    }

    partial void OnPeriodSecondsChanged(int value) => Settings.SetInt("wpf.sampling.seconds", value);
    partial void OnRetentionMinutesChanged(int value) => Settings.SetInt("wpf.sampling.minutes", value);
    partial void OnPinnedChanged(bool value) => PersistBool("wpf.window.pinned", value);
    partial void OnCollapsedChanged(bool value) => PersistBool("wpf.window.collapsed", value);
    partial void OnRememberPositionChanged(bool value) => PersistBool("wpf.window.remember", value);
    partial void OnMiniChartsChanged(bool value) => PersistBool("wpf.monitor.miniCharts", value);
    partial void OnShowLeadersChanged(bool value) => PersistBool("wpf.monitor.leaders", value);
    partial void OnShowTimelineChanged(bool value) => PersistBool("wpf.monitor.timeline", value);
    partial void OnCompactProcessesChanged(bool value) => PersistBool("wpf.monitor.compactProcesses", value);
    partial void OnShowHintsChanged(bool value) => PersistBool("wpf.monitor.hints", value);

    [RelayCommand]
    private void ResetSection(string section)
    {
        switch (section)
        {
            case "appearance":
                Themes.Select(DefaultTheme);
                FontScale = FontScaleManager.DefaultScale;
                ShowPageHeader = true;
                break;
            case "window":
                Pinned = false;
                Collapsed = RememberPosition = true;
                break;
            case "sampling":
                PeriodSeconds = 1;
                RetentionMinutes = 15;
                break;
            case "monitor":
                MiniCharts = ShowLeaders = ShowHints = ShowTimeline = true;
                CompactProcesses = false;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(section));
        }
    }
}
