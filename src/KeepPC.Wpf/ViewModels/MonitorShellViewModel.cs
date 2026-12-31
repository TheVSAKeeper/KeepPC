using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class MonitorShellViewModel : ShellViewModelBase
{
    private readonly NavigationItem _settings;
    public DashboardViewModel Dashboard { get; }
    public SensorsViewModel Sensors { get; }
    internal HistoryPageViewModel History { get; } = new();
    public ProcessesViewModel Processes { get; }
    public PreferencesViewModel Preferences { get; }
    public ToastHostViewModel Toasts { get; }
    public UpdateBannerModel? Banner { get; }
    public bool Pinned => Preferences.Pinned;
    public override IPageHeader? EffectivePageHeader => Preferences.ShowPageHeader ? CurrentPageHeader : null;
    public string PinLabel => Pinned ? "Открепить" : "Поверх окон";
    public bool IsProcesses => Selected?.Content == Processes;
    public bool IsComparison => Selected?.Content == Processes.Comparison;
    public bool IsProcessPage => IsProcesses || IsComparison;
    public bool IsMonitor => Selected?.Content == Dashboard;
    public bool IsSensors => Selected?.Content == Sensors;
    public string PageStatus => IsMonitor ? Dashboard.Status : Selected?.Title ?? "";
    public string Footer => IsMonitor ? Dashboard.Footer : IsSensors ? Sensors.Status : IsProcessPage ? Processes.Status : $"KeepPC   ·   {Selected?.Title}";
    private bool _minimized;
    private readonly ISettingsStore? _store;

    public MonitorShellViewModel(ModalHostViewModel modal, DashboardViewModel dashboard, ProcessesViewModel processes,
        PreferencesViewModel preferences, ToastHostViewModel toasts, DeferredPage<LogsViewModel> logs,
        DeferredPage<DiagnosticsViewModel> diagnostics, AboutViewModel about, IClipboardService clipboard,
        UpdateBannerModel? banner = null, ISettingsStore? store = null) : base(modal)
    {
        Banner = banner;
        Dashboard = dashboard;
        Sensors = new(dashboard);
        Sensors.PropertyChanged += (_, e) =>
        {
            if (IsSensors && e.PropertyName == nameof(Sensors.Status)) OnPropertyChanged(nameof(Footer));
        };
        Processes = processes;
        Preferences = preferences;
        Dashboard.SetLeaderCount(preferences.LeaderCount);
        Toasts = toasts;
        Preferences.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(Preferences.LeaderCount): Dashboard.SetLeaderCount(Preferences.LeaderCount); break;
                case nameof(Preferences.Pinned):
                    OnPropertyChanged(nameof(Pinned));
                    OnPropertyChanged(nameof(PinLabel));
                    break;
                case nameof(Preferences.Collapsed): IsNavCollapsed = Preferences.Collapsed; break;
                case nameof(Preferences.ShowPageHeader):
                    OnPropertyChanged(nameof(EffectivePageHeader));
                    OnPropertyChanged(nameof(ContentMargin));
                    break;
            }
        };
        Processes.PropertyChanged += (_, e) =>
        {
            if (IsProcessPage && e.PropertyName == nameof(Processes.Status)) OnPropertyChanged(nameof(Footer));
        };
        Dashboard.PropertyChanged += (_, e) =>
        {
            if (!IsMonitor) return;
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Dashboard.Status))
                OnPropertyChanged(nameof(PageStatus));
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Dashboard.Footer))
                OnPropertyChanged(nameof(Footer));
        };
        _settings = new("Настройки", PackIconLucideKind.Settings, preferences, key: "settings");
        Sections.Add(new("Монитор", PackIconLucideKind.Activity, dashboard, key: "monitor"));
        Sections.Add(new("Датчики", PackIconLucideKind.Thermometer, Sensors, key: "sensors"));
        Sections.Add(new("Процессы", PackIconLucideKind.List, processes, key: "processes"));
        Sections.Add(new("История", PackIconLucideKind.History, History, key: "history") { KeepAlive = true });
        Sections.Add(new("Сравнение", PackIconLucideKind.GitCompare, processes.Comparison, key: "comparison"));
        Sections.Add(new("Логи", PackIconLucideKind.ScrollText, logs, key: "logs") { StartsBottomGroup = true });
        Sections.Add(new("Диагностика", PackIconLucideKind.Gauge, diagnostics, key: "diagnostics"));
        Sections.Add(new("Возможности", PackIconLucideKind.BookOpen, new FeatureGuideViewModel(clipboard, OpenGuideTarget), key: "features"));
        Sections.Add(new("О программе", PackIconLucideKind.Info, about, key: "about"));
        about.OpenFeatures = () => NavigateByKey("features");
        IsNavCollapsed = preferences.Collapsed;
        _store = store;
        var key = store?.GetStringValue("wpf.lastPage");
        if (key == "processes" && store?.GetBool("wpf.processes.comparing", false) == true && processes.CanCompare)
            key = "comparison";
        if (store?.GetBool("wpf.processes.comparing", false) == true) store.SetBool("wpf.processes.comparing", false);
        Selected = Sections.Append(_settings).FirstOrDefault(item => item.Key == key) ?? Sections[0];
    }

    public bool ShiftHeld
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            UpdateShiftPause();
        }
    }

    private void UpdateShiftPause()
    {
        Dashboard.SetShiftPause(ShiftHeld && IsMonitor);
        Sensors.SetShiftPause(ShiftHeld && IsSensors);
        Processes.SetShiftPause(ShiftHeld && IsProcessPage);
    }

    public bool Minimized
    {
        set
        {
            _minimized = value;
            Processes.Active = !value && IsProcessPage;
            Dashboard.SetHidden(value || Selected != Sections[0]);
            Sensors.Active = !value && IsSensors;
        }
    }

    protected override void OnSelectionChanged(NavigationItem? value)
    {
        base.OnSelectionChanged(value);
        if (value != null) _store?.SetValue("wpf.lastPage", value.Key);
        if (value?.Content is DeferredPage deferred)
        {
            CurrentPageHeader = deferred.Content as IPageHeader;
            CurrentPageStatus = deferred.Content as IPageStatus;
            CurrentPageRefresh = deferred.Content as IPageRefresh;
        }
        Processes.Comparing = IsComparison;
        Processes.Active = !_minimized && IsProcessPage;
        Dashboard.SetHidden(_minimized || !IsMonitor);
        Sensors.Active = !_minimized && IsSensors;
        UpdateShiftPause();
        OnPropertyChanged(nameof(IsSensors));
        OnPropertyChanged(nameof(IsMonitor));
        OnPropertyChanged(nameof(IsProcesses));
        OnPropertyChanged(nameof(IsComparison));
        OnPropertyChanged(nameof(IsProcessPage));
        OnPropertyChanged(nameof(PageStatus));
        OnPropertyChanged(nameof(Footer));
    }

    protected override void OnNavCollapsedChanged(bool value) => Preferences.Collapsed = value;

    protected override IEnumerable<NavigationItem> GetExtraNavigationItems() => [_settings];
    protected override void NavigateToSettings() => Selected = _settings;

    internal bool OpenGuideTarget(FeatureGuideTarget target)
    {
        if (target.Section is { } section)
        {
            if (target.Page != "settings" || target.Resource != null ||
                !Preferences.Sections.Items.Any(item => item.Key == section)) return false;
            Preferences.Sections.Filter("");
            Preferences.Sections.Restore(section);
            Preferences.GuideSectionToFocus = Preferences.Sections.Selected;
        }
        else if (target.Resource is { } resource)
        {
            if (target.Page != "monitor" || Dashboard.Rows.FirstOrDefault(row => row.Metric.Key == resource) is not { } row)
                return false;
            Dashboard.Selected = row;
        }
        return NavigateByKey(target.Page);
    }

    [RelayCommand]
    private void OpenComparison() => NavigateByKey("comparison");

    [RelayCommand]
    private void ChooseProcesses() => NavigateByKey("processes");

    [RelayCommand]
    private void TogglePin() => Preferences.Pinned = !Pinned;
}
