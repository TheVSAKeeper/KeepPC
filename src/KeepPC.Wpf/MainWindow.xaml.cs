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
    private bool _closing;
    private bool _saveBounds;

    public MainWindow(MonitorShellViewModel shell, ISettingsStore settings, MonitorFeed feed)
    {
        _shell = shell;
        _settings = settings;
        _feed = feed;
        InitializeComponent();
        DataContext = shell;
        StateChanged += (_, _) => shell.Minimized = WindowState == WindowState.Minimized;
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
        _watch = _feed.WatchAsync(_shell.Dashboard, _stop.Token);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_watch is { IsCompleted: false })
        {
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            _stop.Cancel();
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
