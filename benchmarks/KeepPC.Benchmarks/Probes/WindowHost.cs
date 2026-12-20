using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using KeepPC.Monitor;
using KeepPC.Windows;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;
using KeepShell.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KeepPC.Benchmarks.Probes;

internal sealed class WindowHost
{
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _collecting;
    internal Guid Id { get; } = Guid.NewGuid();
    internal ProbeRun Run { get; }
    internal MainWindow Window { get; }
    internal MonitorShellViewModel Shell { get; }
    internal MonitorSession Session { get; }
    internal bool Collecting => _collecting;

    private WindowHost(ProbeRun run, IServiceProvider services)
    {
        Run = run;
        Session = new MonitorSession(ProbeWorker.Name(Id), (period, token) =>
        {
            _collecting = true;
            return WindowsSampler.Observe(period, token);
        });
        Shell = services.GetRequiredService<MonitorShellViewModel>();
        var feed = ActivatorUtilities.CreateInstance<MonitorFeed>(services, Session);
        Window = ActivatorUtilities.CreateInstance<MainWindow>(services, feed);
        Window.Width = 671;
        Window.Height = 828;
        Window.Closed += (_, _) => _closed.TrySetResult();
    }

    internal async Task<HistoryReport> StartAsync(bool owner)
    {
        Window.Start(remember: false);
        await NextAsync(0);
        var first = await ReadAsync();
        ProbeRun.Require(Collecting == owner && first.SessionId == Shell.Dashboard.Report?.SessionId,
            "Не совпали владелец сборщика и источник данных окна.");
        Run.Record("collector", new { Owner = owner, PeriodSeconds = first.Period.TotalSeconds });
        return first;
    }

    internal Task<HistoryReport> ReadAsync() =>
        Session.ReadAsync(new HistoryQuery(2, 1, 0), CancellationToken.None);

    internal async Task NextAsync(long previous)
    {
        var page = Shell.Dashboard;
        if (page.LastSequence > previous && !page.Disconnected) return;
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, PropertyChangedEventArgs args)
        {
            if (page.Disconnected || page.LastSequence > previous) next.TrySetResult();
        }
        page.PropertyChanged += Changed;
        try
        {
            if (!page.Disconnected) await Task.WhenAny(next.Task, _closed.Task);
            ProbeRun.Require(!page.Disconnected && !_closed.Task.IsCompleted, "Окно потеряло связь со сборщиком.");
        }
        finally { page.PropertyChanged -= Changed; }
    }

    internal Task CloseAsync()
    {
        if (Window.IsVisible) Window.Close();
        return _closed.Task;
    }

    internal async Task SettleAsync()
    {
        Window.UpdateLayout();
        await Window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
    }

    internal async Task ShowAsync(string page)
    {
        Window.Show();
        ProbeRun.Require(Shell.NavigateByKey(page), "Страница недоступна.");
        await SettleAsync();
    }

    internal async Task FramesAsync(string name, int count, Action<int> display)
    {
        var frames = new double[count];
        var updates = new double[count];
        await Run.ObserveAsync(name, async () =>
        {
            for (int i = 0; i < frames.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                display(i);
                updates[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                await SettleAsync();
                frames[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
        });
        Run.Timings(name + "-updates", updates);
        Run.Timings(name + "-frames", frames);
    }

    internal static Task RunAsync(ProbeRun run, Func<WindowHost, Task> check)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/KeepPC.Desktop;component/Resources/AppResources.xaml")
        });
        App.RegisterThemes();
        var operation = app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var settings = new SettingsStore(run.FileName("monitor.toml"));
                await using var services = App.ConfigureServices(settings, preview: new GalleryUpdates());
                App.InitializePresentation(services, settings, 1);
                var host = new WindowHost(run, services);
                app.MainWindow = host.Window;
                try { await check(host); }
                finally { if (host.Window.IsVisible) await host.CloseAsync(); }
            }
            finally { app.Shutdown(); }
        });
        app.Run();
        return operation.Task.Unwrap();
    }
}
