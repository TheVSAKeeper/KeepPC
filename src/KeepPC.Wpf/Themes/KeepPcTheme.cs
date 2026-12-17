using KeepShell.Bootstrap;
using MahApps.Metro.IconPacks;

[assembly: ThemeModule(typeof(KeepPC.Wpf.Themes.KeepPcTheme))]

namespace KeepPC.Wpf.Themes;

public sealed class KeepPcTheme : IThemeModule
{
    public const string Key = "keeppc";

    public ThemeDefinition Definition { get; } = new(
        Key,
        new Uri("pack://application:,,,/KeepPC.Desktop;component/Themes/KeepPC.xaml"),
        ThemeManager.DefaultDark.Tokens,
        IsDark: true)
    {
        DisplayName = "KeepPC",
        Icon = PackIconLucideKind.Activity
    };
}
