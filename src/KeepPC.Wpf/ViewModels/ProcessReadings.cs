using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

internal sealed partial class ProcessReadings(ProcessLiveEntry original) : ObservableObject
{
    private string? _pendingError;
    private bool _manual;
    private bool _shift;
    private string _status = original.StartedAtUtc.HasValue ? "Ожидание замера" : "Время запуска неизвестно";

    public bool CanTrack => original.StartedAtUtc.HasValue;
    public bool Paused => _manual || _shift;
    public string PauseLabel => _manual ? "Продолжить" : _shift ? "Оставить на паузе" : "Пауза (удерживайте Shift для временной паузы)";
    public string Status => Paused ? $"Пауза   ·   {_status}" : _status;
    public ObservableCollection<ResourceCard> Cards { get; } = [];

    [RelayCommand]
    private void TogglePause()
    {
        _manual = !_manual;
        RefreshPause();
    }

    internal void SetShiftPause(bool held)
    {
        if (_shift == held || !CanTrack) return;
        _shift = held;
        RefreshPause();
    }

    private void RefreshPause()
    {
        if (!Paused && _pendingError is { } message) Clear(message);
        OnPropertyChanged(nameof(Paused));
        OnPropertyChanged(nameof(PauseLabel));
        OnPropertyChanged(nameof(Status));
    }

    internal void Update(DateTimeOffset time, IReadOnlyList<ProcessLiveEntry> processes)
    {
        if (Paused || !CanTrack) return;
        var current = processes.FirstOrDefault(p => p.Pid == original.Pid && p.StartedAtUtc == original.StartedAtUtc);
        if (current == null)
        {
            Clear("Процесс не найден в текущем замере");
            return;
        }
        SetProperty(ref _status, time.LocalDateTime.ToString("HH:mm:ss"), nameof(Status));
        Show(ProcessProfile.Statistics(current));
    }

    internal void Clear(string message)
    {
        if (!CanTrack) return;
        _pendingError = Paused ? message : null;
        if (Paused) return;
        SetProperty(ref _status, message, nameof(Status));
        Show([]);
    }

    private void Show(ResourceCard[] cards)
    {
        if (cards.Length == 0)
        {
            if (Cards.Count != 0) Cards.Clear();
            return;
        }
        for (int i = 0; i < cards.Length; i++)
        {
            if (i == Cards.Count) Cards.Add(cards[i]);
            else if (Cards[i] != cards[i]) Cards[i] = cards[i];
        }
    }
}
