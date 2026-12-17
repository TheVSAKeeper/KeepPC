using KeepShell.Bootstrap;
using KeepShell.ViewModels;

namespace KeepPC.Wpf.ViewModels;

public sealed class PreferencesViewModel(ISettingsStore settings, ThemeSelectionViewModel themes)
    : ShellPreferencesBase(settings, new ShellPreferencesKeys("headers", "notifications", ScaleKey))
{
    public const string ScaleKey = "fontScale";
    public ThemeSelectionViewModel Themes { get; } = themes;
}
