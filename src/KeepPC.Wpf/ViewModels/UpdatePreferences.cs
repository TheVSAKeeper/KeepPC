using CommunityToolkit.Mvvm.Input;
using KeepPC.Updates;
using KeepShell.Services.Platform;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class UpdatePreferences(IUpdateSettings settings, IUpdateCoordinator coordinator,
    UpdateOptions options, IUpdateEnvironment environment, IUiDispatcher dispatcher, IShellLauncher launcher)
    : UpdateSettingsSectionViewModelBase(settings, coordinator, options, environment, dispatcher)
{
    public const string Repository = ProductInstallation.Repository;
    public const string Releases = "https://github.com/" + Repository + "/releases";
    public string VersionText => $"KeepPC {Environment.CurrentVersion.ToString(3)}";

    public static UpdateOptions Defaults() => ProductInstallation.Options();

    [RelayCommand]
    private void OpenReleases() => launcher.Open(Releases);

    public void Reset()
    {
        var defaults = Defaults();
        AutomaticCheckEnabled = defaults.AutomaticCheckEnabled;
        CheckIntervalHours = defaults.CheckInterval.TotalHours;
        ApplyMode = defaults.ApplyMode;
        ResetSkippedCommand.Execute(null);
    }
}
