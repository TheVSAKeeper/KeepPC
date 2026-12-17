using KeepShell.Services.Platform;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;

namespace KeepPC.Wpf.ViewModels;

public sealed class UpdateBannerModel(IUpdateCoordinator coordinator, IUiDispatcher dispatcher, IShellLauncher launcher)
    : UpdateBannerViewModelBase(coordinator, dispatcher, launcher)
{
    private readonly IShellLauncher _launcher = launcher;

    protected override Task ShowNotesAsync(UpdateCandidate candidate, CancellationToken cancellationToken)
    {
        _launcher.Open(UpdatePreferences.Releases);
        return Task.CompletedTask;
    }
}
