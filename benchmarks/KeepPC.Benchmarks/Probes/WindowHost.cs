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
        Session = new MonitorSession(ProbeCollector.Name(Id), (period, token) =>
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
