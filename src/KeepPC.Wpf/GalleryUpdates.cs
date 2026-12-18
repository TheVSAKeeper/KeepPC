using KeepShell.Updates;

namespace KeepPC.Wpf;

internal sealed class GalleryUpdates : IUpdateCoordinator
{
    public event EventHandler? Changed;
    public bool IsUpdatable => true;
    public UpdateStage Stage { get; private set; }
    public UpdateCandidate? Candidate { get; private set; }
    public PendingUpdate? Pending { get; private set; }
    public int Progress => 47;
    public string? Error => Stage == UpdateStage.Failed ? "Нет подключения к серверу обновлений." : null;

    public void Show(UpdateStage stage)
    {
        Stage = stage;
        Candidate = stage == UpdateStage.Idle ? null : new(new Version(1, 3, 0), "v1.3.0",
            new(UpdateKind.Directory, "x64", true, 11, "update.zip", null, 0), "", "https://github.com/TheVSAKeeper/KeepPC/releases", "",
            [
                new("KeepPC 1.3.0", "v1.3.0", "", [new("Появился поиск по возможностям KeepPC.", [])], null),
                new("KeepPC 1.2.2", "v1.2.2", "", [new("График сохраняет высоту при смене активных процессов.", [])], null)
            ]);
        Pending = stage == UpdateStage.ReadyToApply ? new("1.3.0", "", "", "") : null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool RestorePending() => false;
    public Task<bool> CheckAsync(bool manual, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<bool> DownloadAsync(CancellationToken cancellationToken) => Task.FromResult(false);
    public Task CancelPendingDownloadsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public bool DiscardPending(Version? version = null) => false;
    public void Skip() => Show(UpdateStage.Idle);
    public void Dismiss() => Show(UpdateStage.Idle);
}
