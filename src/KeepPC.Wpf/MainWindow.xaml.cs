using KeepShell.Updates;
using System.ComponentModel;
using System.Windows;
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
        ShiftPause.Attach(this, held => shell.ShiftHeld = held);
        StateChanged += (_, _) => shell.Minimized = WindowState == WindowState.Minimized;
    }

    internal MonitorFeed Feed => _feed;

    private void FitUpdateLabel(object sender, SizeChangedEventArgs e) =>
        ((System.Windows.Controls.DockPanel)sender).Tag = e.NewSize.Width < 42 * FontSize ? Visibility.Collapsed : Visibility.Visible;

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
        if (_watch != null)
        {
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            PendingUpdate? prepared = null;
            try
            {
                if (_saveBounds && _updates.IsUpdatable && _updates.PreparedUpdate == null)
                    _updates.RestorePending();
                prepared = _saveBounds && _updates.IsUpdatable ? _updates.PreparedUpdate : null;
                if (prepared != null) _feed.ArmUpdateShutdown();
            }
            catch (Exception ex) { _feed.ReportShutdownError(ex); }
            try
            {
                await Task.WhenAll(_watch, _stop.CancelAsync(), _updates.CancelPendingDownloadsAsync());
                if (prepared != null) _feed.CompleteUpdateShutdown(prepared == _updates.PreparedUpdate);
            }
            catch (Exception ex) { _feed.ReportShutdownError(ex); }
            await Dispatcher.InvokeAsync(() =>
            {
                _watch = null;
                Close();
            });
            return;
        }
        if (_saveBounds && _shell.Preferences.RememberPosition) WindowPlacement.Save(this, _settings, Placement);
        _shell.History.Close();
        _stop.Dispose();
        base.OnClosing(e);
    }

    internal long LastSequence => _shell.Dashboard.LastSequence;
}
