using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class MonitorShellViewModel : ShellViewModelBase
{
    private readonly NavigationItem _settings;
    public DashboardViewModel Dashboard { get; }
    public ProcessesViewModel Processes { get; }
    public PreferencesViewModel Preferences { get; }
    public ToastHostViewModel Toasts { get; }
    public bool Pinned => Preferences.Pinned;
    public override IPageHeader? EffectivePageHeader => Preferences.ShowPageHeader ? CurrentPageHeader : null;
    public string PinLabel => Pinned ? "Открепить" : "Поверх окон";
    public bool IsMonitor => Selected?.Content == Dashboard;
    public string PageStatus => IsMonitor ? Dashboard.Status : Selected?.Title ?? "";
    public string Footer => _writeFailed ? "Не удалось сохранить настройки" :
        IsMonitor ? Dashboard.Footer : $"KeepPC   ·   {Selected?.Title}";
    private bool _writeFailed;
    private bool _minimized;

    public MonitorShellViewModel(ModalHostViewModel modal, DashboardViewModel dashboard, ProcessesViewModel processes,
        PreferencesViewModel preferences, ToastHostViewModel toasts, DeferredPage<LogsViewModel> logs,
        DeferredPage<DiagnosticsViewModel> diagnostics, AboutViewModel about) : base(modal)
    {
        Dashboard = dashboard;
        Processes = processes;
        Preferences = preferences;
        Toasts = toasts;
        Preferences.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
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
        Sections.Add(new("Процессы", PackIconLucideKind.List, processes, key: "processes"));
        Sections.Add(new("Логи", PackIconLucideKind.ScrollText, logs, key: "logs"));
        Sections.Add(new("Диагностика", PackIconLucideKind.Gauge, diagnostics, key: "diagnostics"));
        Sections.Add(new("О программе", PackIconLucideKind.Info, about, key: "about"));
        IsNavCollapsed = preferences.Collapsed;
        Selected = Sections[0];
    }

    public bool Minimized
    {
        set
        {
            _minimized = value;
            Processes.Active = !value && Selected?.Content == Processes;
            Dashboard.SetHidden(value || Selected != Sections[0]);
        }
    }

    protected override void OnSelectionChanged(NavigationItem? value)
    {
        base.OnSelectionChanged(value);
        if (value?.Content is DeferredPage deferred)
        {
            CurrentPageHeader = deferred.Content as IPageHeader;
            CurrentPageStatus = deferred.Content as IPageStatus;
            CurrentPageRefresh = deferred.Content as IPageRefresh;
        }
        Processes.Active = !_minimized && value?.Content == Processes;
        Dashboard.SetHidden(_minimized || !IsMonitor);
        OnPropertyChanged(nameof(IsMonitor));
        OnPropertyChanged(nameof(PageStatus));
        OnPropertyChanged(nameof(Footer));
    }

    protected override void OnNavCollapsedChanged(bool value) => Preferences.Collapsed = value;

    protected override IEnumerable<NavigationItem> GetExtraNavigationItems() => [_settings];
    protected override void NavigateToSettings() => Selected = _settings;

    public void SettingsFailed()
    {
        _writeFailed = true;
        OnPropertyChanged(nameof(Footer));
    }

    [RelayCommand]
    private void TogglePin() => Preferences.Pinned = !Pinned;
}
