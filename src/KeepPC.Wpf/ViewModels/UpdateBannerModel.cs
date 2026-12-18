using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Services;
using KeepShell.Services.Platform;
using KeepShell.ViewModels;
using MahApps.Metro.IconPacks;
using KeepShell.Updates;
using KeepShell.Updates.Wpf;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class UpdateBannerModel(IUpdateCoordinator coordinator, IUiDispatcher dispatcher, IShellLauncher launcher,
    IUpdateEnvironment environment, IDialogService dialogs, ToastHostViewModel toasts)
    : UpdateBannerViewModelBase(coordinator, dispatcher, launcher)
{
    private readonly IShellLauncher _launcher = launcher;
    public event EventHandler? RestartRequested;
    public string Label => Stage switch
    {
        UpdateStage.Downloading => $"{Progress} %",
        UpdateStage.ReadyToApply => "Обновить",
        UpdateStage.Failed => "Повторить",
        UpdateStage.Available when Coordinator.Candidate is { } candidate => UpdateVersioning.FormatForDisplay(candidate.Version),
        _ => ""
    };

    public string Hint => Stage switch
    {
        UpdateStage.Downloading => $"Загружено {Label}. Нажмите для отмены",
        UpdateStage.ReadyToApply => "Обновление готово к установке",
        UpdateStage.Failed => Coordinator.Error ?? "Не удалось получить обновление",
        _ => $"Доступна версия {Label}. Посмотреть изменения"
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Stage) or nameof(Progress) or nameof(Message))
        {
            OnPropertyChanged(nameof(Label));
            OnPropertyChanged(nameof(Hint));
        }
    }

    [RelayCommand]
    private async Task CheckForUpdateAsync(CancellationToken token)
    {
        if (Stage == UpdateStage.Downloading) return;
        await Coordinator.CheckAsync(true, token);
        if (Stage == UpdateStage.Idle) toasts.Show("Установлена последняя версия KeepPC.");
        else if (Stage != UpdateStage.Downloading) await DetailsCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task DetailsAsync(CancellationToken token)
    {
        if (Stage == UpdateStage.Downloading)
        {
            await Coordinator.CancelPendingDownloadsAsync(token);
            return;
        }
        if (Stage == UpdateStage.Failed)
        {
            var failure = new UpdateDetailsDialogViewModel("Не удалось обновить KeepPC", PackIconLucideKind.TriangleAlert,
                [], Hint, Coordinator.ManualDownloadUrl, "Повторить", UpdateDetailsAction.Install, "Закрыть");
            if (!await dialogs.ShowAsync(failure) || Stage != UpdateStage.Failed) return;
            if (failure.ChosenAction == UpdateDetailsAction.OpenReleasePage)
            {
                OpenDownloadCommand.Execute(null);
                if (!string.IsNullOrEmpty(CopyAddress)) toasts.Show(CopyAddress);
                return;
            }
            await RetryCommand.ExecuteAsync(null);
            if (Stage == UpdateStage.Failed) return;
        }
        while (Coordinator.Candidate != null || Coordinator.PreparedUpdate != null)
        {
            var candidate = Coordinator.Candidate;
            var pending = Coordinator.PreparedUpdate;
            var details = candidate == null ? null : UpdateDetailsDialogViewModel.ForCandidate(candidate,
                environment.CurrentVersion, UpdateDeliveryMode.SingleFileSwap, pending != null);
            var version = UpdateVersioning.FormatForDisplay(pending?.Version ?? candidate!.Version.ToString());
            var dialog = new UpdateDetailsDialogViewModel(pending == null ? "Доступно обновление" : "Обновление готово",
                PackIconLucideKind.Download, details?.Entries ?? [],
                $"Установлена {environment.CurrentVersion.ToString(3)} · Доступна {version}\nKeepPC и CLI обновятся вместе.",
                candidate?.NotesUrl ?? UpdatePreferences.Releases, pending == null ? "Скачать" : "Обновить и перезапустить",
                UpdateDetailsAction.Install, pending == null ? "Позже" : "При выходе");
            if (!await dialogs.ShowAsync(dialog)) return;
            if (dialog.ChosenAction == UpdateDetailsAction.OpenReleasePage)
            {
                _launcher.Open(dialog.ReleaseUrl!);
                return;
            }
            if (dialog.ChosenAction != UpdateDetailsAction.Install || candidate != Coordinator.Candidate ||
                pending != Coordinator.PreparedUpdate) return;
            if (pending != null)
            {
                RestartRequested?.Invoke(this, EventArgs.Empty);
                return;
            }
            if (!await Coordinator.DownloadAsync(token) || Coordinator.PreparedUpdate == null) return;
        }
    }

    protected override Task ShowNotesAsync(UpdateCandidate candidate, CancellationToken cancellationToken) =>
        DetailsCommand.ExecuteAsync(null);
}
