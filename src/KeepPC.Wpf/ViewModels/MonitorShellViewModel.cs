using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class MonitorShellViewModel : ShellViewModelBase
{
    private readonly NavigationItem _settings;
    public DashboardViewModel Dashboard { get; }
    public bool Pinned { get; private set; }
    public string PinLabel => Pinned ? "Открепить" : "Поверх окон";
    public string Footer => _writeFailed ? "Не удалось сохранить настройки" : Dashboard.Footer;
    private bool _writeFailed;
    private bool _minimized;

    public MonitorShellViewModel(ModalHostViewModel modal, DashboardViewModel dashboard,
        PreferencesViewModel preferences) : base(modal)
    {
        Dashboard = dashboard;
        Dashboard.PropertyChanged += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Dashboard.Footer))
                OnPropertyChanged(nameof(Footer));
        };
        _settings = new("Настройки", PackIconLucideKind.Settings, preferences, key: "settings");
        Sections.Add(new("Монитор", PackIconLucideKind.Activity, dashboard, key: "monitor"));
        IsNavCollapsed = true;
        Selected = Sections[0];
    }

    public bool Minimized
    {
        set
        {
            _minimized = value;
            Dashboard.SetHidden(value || Selected == _settings);
        }
    }

    protected override void OnSelectionChanged(NavigationItem? value)
    {
        base.OnSelectionChanged(value);
        Dashboard.SetHidden(_minimized || value == _settings);
    }

    protected override IEnumerable<NavigationItem> GetExtraNavigationItems() => [_settings];
    protected override void NavigateToSettings() => Selected = _settings;

    public void SettingsFailed()
    {
        _writeFailed = true;
        OnPropertyChanged(nameof(Footer));
    }

    [RelayCommand]
    private void TogglePin()
    {
        Pinned = !Pinned;
        OnPropertyChanged(nameof(Pinned));
        OnPropertyChanged(nameof(PinLabel));
    }
}
