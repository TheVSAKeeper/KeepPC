using System.IO;
using System.Security;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using MahApps.Metro.IconPacks;
using Microsoft.Win32;

namespace KeepPC.Wpf.Themes;

internal sealed class WindowsTheme : IDisposable
{
    private const string SystemKey = "system";
    private readonly IUiDispatcher _dispatcher;

    public WindowsTheme(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Register();
    }

    public static void Register()
    {
        bool light = IsLight();
        if (ThemeManager.Find(SystemKey)?.IsDark == !light) return;
        var source = light ? ThemeManager.DefaultLight : ThemeManager.DefaultDark;
        ThemeManager.Register(source with
        {
            Key = SystemKey,
            DisplayName = "Как в Windows",
            Icon = PackIconLucideKind.Monitor,
            PreviewPalette = ThemeManager.DefaultLight.Palette,
            AlternatePreviewPalette = ThemeManager.DefaultDark.Palette
        });
        if (ThemeManager.Current?.Key == SystemKey) ThemeManager.Apply(SystemKey);
    }

    private static bool IsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return true;
        }
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) _dispatcher.Invoke(Register);
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
}
