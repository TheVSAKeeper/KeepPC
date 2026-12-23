using KeepShell.Updates;

namespace KeepPC.Wpf;

internal sealed class GalleryUpdates : IUpdateCoordinator
{
    private readonly IReadOnlyList<JournalRelease> _history = ViewModels.AboutViewModel.ReadNotes();
    public Version InstalledVersion => Version.Parse(_history[2].Version);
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
        var releases = _history.Take(2).Select(release =>
            new ReleaseChangelogEntry("KeepPC " + release.Version, "v" + release.Version, "",
                release.Groups.SelectMany(group => group.Items).ToArray(), null, release.Groups)).ToArray();
        var tag = releases[0].TagName;
        Candidate = stage == UpdateStage.Idle ? null : new(Version.Parse(tag[1..]), tag,
            new(UpdateKind.Directory, "x64", true, 11, "update.zip", null, 0), "", "https://github.com/TheVSAKeeper/KeepPC/releases", "",
            releases);
        Pending = stage == UpdateStage.ReadyToApply ? new(tag[1..], "", "", "") : null;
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
