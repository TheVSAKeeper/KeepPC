using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;

namespace KeepPC.Wpf.ViewModels;

public sealed class TitleThemes : ObservableObject
{
    private readonly ThemeSelectionViewModel _themes;
    private readonly ISettingsStore _settings;

    public TitleThemes(ThemeSelectionViewModel themes, ISettingsStore settings)
    {
        _themes = themes;
        _settings = settings;
        Buttons = ReadButtons();
        themes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(themes.Options))
            {
                Buttons = ReadButtons();
                OnPropertyChanged(nameof(Buttons));
                Refresh();
            }
            if (e.PropertyName == nameof(themes.CurrentKey)) OnPropertyChanged(nameof(CurrentKey));
        };
    }

    public IReadOnlyList<TitleThemeButton> Buttons { get; private set; }
    public IReadOnlyList<TitleThemeButton> Options => UseDropdown ? Buttons.Where(b => b.Visible).ToArray() : Buttons;
    public bool UseDropdown => Buttons.Count(b => b.Visible) > 4;
    public bool HasButtons => Buttons.Any(b => b.Visible);
    public string? CurrentKey
    {
        get => _themes.CurrentKey;
        set
        {
            if (value != null) _themes.CurrentKey = value;
            OnPropertyChanged();
        }
    }

    public void Reset()
    {
        foreach (var button in Buttons) button.Visible = true;
    }

    private TitleThemeButton[] ReadButtons() => _themes.Options
        .Select(theme => new TitleThemeButton(theme, _settings, Refresh)).ToArray();

    private void Refresh()
    {
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(UseDropdown));
        OnPropertyChanged(nameof(HasButtons));
        OnPropertyChanged(nameof(CurrentKey));
    }
}

public sealed class TitleThemeButton(ThemeDefinition theme, ISettingsStore settings, Action refresh) : ObservableObject
{
    private bool _visible = settings.GetBool(SettingKey(theme), true);
    public ThemeDefinition Theme => theme;
    public string Key => Theme.Key;
    public string DisplayName => Theme.DisplayName;
    public MahApps.Metro.IconPacks.PackIconLucideKind Icon => Theme.Icon;
    public bool Visible
    {
        get => _visible;
        set
        {
            if (!SetProperty(ref _visible, value)) return;
            settings.SetBool(SettingKey(Theme), value);
            refresh();
        }
    }

    private static string SettingKey(ThemeDefinition theme) => $"wpf.appearance.theme.{theme.Key}";
}
