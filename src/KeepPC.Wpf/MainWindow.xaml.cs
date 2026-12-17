using KeepShell.Updates;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf;

public partial class MainWindow : Window
{
    private static readonly WindowPlacementKeys Placement = new("left", "top", "width", "height", "maximized");
    private readonly MonitorShellViewModel _shell;
    private readonly ISettingsStore _settings;
    private readonly MonitorFeed _feed;
    private readonly CancellationTokenSource _stop = new();
    private Task? _watch;
    private readonly IUpdateCoordinator _updates;
    private bool _closing;
    private bool _saveBounds;

    public MainWindow(MonitorShellViewModel shell, ISettingsStore settings, MonitorFeed feed, IUpdateCoordinator updates)
    {
        _shell = shell;
        _settings = settings;
        _feed = feed;
        InitializeComponent();
        _updates = updates;
        DataContext = shell;
        StateChanged += (_, _) => shell.Minimized = WindowState == WindowState.Minimized;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        InputManager.Current.PreProcessInput += TrackShift;
        _shell.ShiftHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        InputManager.Current.PreProcessInput -= TrackShift;
        _shell.ShiftHeld = false;
        base.OnDeactivated(e);
    }

    private void TrackShift(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is KeyEventArgs key && !key.IsRepeat &&
            (key.RoutedEvent == Keyboard.PreviewKeyDownEvent || key.RoutedEvent == Keyboard.PreviewKeyUpEvent) &&
            (key.Key == Key.System ? key.SystemKey : key.Key) is Key.LeftShift or Key.RightShift)
            _shell.ShiftHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
    }

    internal void Start(bool remember)
    {
        _saveBounds = remember;
        if (remember && _shell.Preferences.RememberPosition)
        {
            WindowPlacement.Restore(this, _settings, Placement);
            if (double.IsNaN(Left))
                SourceInitialized += (_, _) => DisplayPlacement.MoveToSecondaryScreen(this);
        }
        Show();
        var feed = _feed.WatchAsync(_shell.Dashboard, _stop.Token);
        _watch = remember && _updates.IsUpdatable ? Task.WhenAll(feed, CheckUpdatesAsync(_stop.Token)) : feed;
    }

    private async Task CheckUpdatesAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(UpdateSchedule.MinimumInterval);
        try
        {
            do
            {
                if (_updates.Pending == null && !_updates.RestorePending())
                    await _updates.CheckAsync(false, token);
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_watch is { IsCompleted: false })
        {
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            _stop.Cancel();
            await _updates.CancelPendingDownloadsAsync();
            await _watch;
            await Dispatcher.InvokeAsync(Close);
            return;
        }
        if (_saveBounds && _shell.Preferences.RememberPosition) WindowPlacement.Save(this, _settings, Placement);
        _stop.Dispose();
        base.OnClosing(e);
    }

    internal long LastSequence => _shell.Dashboard.LastSequence;
}
