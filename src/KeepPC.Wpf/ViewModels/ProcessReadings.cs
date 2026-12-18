using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

internal sealed partial class ProcessReadings : ObservableObject
{
    private const string Missing = "–";
    private const string Exited = "Процесс завершился. Показан исходный замер.";
    private readonly ProcessLiveEntry _original;
    private readonly DateTimeOffset? _sampleTime;
    private readonly ResourceCard[] _missingCards;
    private string? _pendingError;
    private readonly PauseState _pause = new();
    private string _status;
    private DateTimeOffset? _currentTime;
    private DateTimeOffset? _latestTime;
    private bool _useOriginal;
    private bool _exited;

    internal ProcessReadings(ProcessLiveEntry original, DateTimeOffset? sampleTime = null, bool preferOriginal = false)
    {
        _original = original;
        _sampleTime = sampleTime;
        _useOriginal = preferOriginal || !CanTrack;
        _status = CanTrack ? "Ожидание текущего замера" : "Время запуска неизвестно";
        OriginalCards = ProcessProfile.Statistics(original, Missing);
        _missingCards = OriginalCards.Select(card => new ResourceCard(card.Title, Missing)).ToArray();
        Cards = new(_missingCards);
    }

    public bool CanTrack => _original.StartedAtUtc.HasValue && CanUseCurrent;
    public bool CanUseCurrent => !_exited;
    public bool UseOriginal
    {
        get => _useOriginal;
        set
        {
            if ((!value && !CanUseCurrent) || !SetProperty(ref _useOriginal, value)) return;
            OnPropertyChanged(nameof(SampleTime));
            OnPropertyChanged(nameof(Status));
        }
    }

    public bool Paused => _pause.Paused;
    public string PauseLabel => _pause.Label;
    public string SampleTime
    {
        get
        {
            var time = UseOriginal ? _sampleTime : _currentTime;
            return time?.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss") ?? "Время замера неизвестно";
        }
    }
    public string Status => _exited ? Exited : (Paused, UseOriginal, _status) switch
    {
        (true, false, { Length: > 0 }) => $"Пауза · {_status}",
        (true, _, _) => "Пауза",
        (false, true, _) => "",
        _ => _status
    };
    public ResourceCard[] OriginalCards { get; }
    public ObservableCollection<ResourceCard> Cards { get; }

    [RelayCommand]
    private void TogglePause()
    {
        _pause.Toggle();
        RefreshPause();
    }

    internal void SetShiftPause(bool held)
    {
        if (!_original.StartedAtUtc.HasValue || !_pause.SetShift(held)) return;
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
        if (!CanTrack || time < _sampleTime || time < _latestTime) return;
        _latestTime = time;
        var current = processes.FirstOrDefault(p => p.Pid == _original.Pid);
        if (current?.StartedAtUtc != _original.StartedAtUtc)
        {
            if (current?.StartedAtUtc is { } started && started > _original.StartedAtUtc && started <= time)
                ConfirmExit();
            else
                CheckForExit();
            if (!Paused) Clear("Процесс не найден в текущем замере", time);
            return;
        }
        if (Paused || current == null) return;
        SetProperty(ref _currentTime, time, nameof(SampleTime));
        SetProperty(ref _status, "", nameof(Status));
        Show(ProcessProfile.Statistics(current, Missing));
    }

    internal void CheckForExit()
    {
        if (!CanTrack || _original.Pid <= 0) return;
        try
        {
            using var process = Process.GetProcessById(_original.Pid);
            if (process.HasExited || new DateTimeOffset(process.StartTime) > _original.StartedAtUtc) ConfirmExit();
        }
        catch (ArgumentException) { ConfirmExit(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
    }

    private void ConfirmExit()
    {
        _exited = true;
        _pendingError = null;
        UseOriginal = true;
        OnPropertyChanged(nameof(CanTrack));
        OnPropertyChanged(nameof(CanUseCurrent));
        OnPropertyChanged(nameof(Status));
    }

    internal void Clear(string message, DateTimeOffset? time = null)
    {
        if (!CanTrack) return;
        _pendingError = Paused ? message : null;
        if (Paused) return;
        SetProperty(ref _currentTime, time, nameof(SampleTime));
        SetProperty(ref _status, message, nameof(Status));
        Show(_missingCards);
    }

    private void Show(ResourceCard[] cards)
    {
        for (int i = 0; i < cards.Length; i++)
        {
            if (Cards[i] != cards[i]) Cards[i] = cards[i];
        }
    }
}
