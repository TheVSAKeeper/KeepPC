using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using KeepShell.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

public partial class App : Application
{
    private KeepShellLogging? _logging;
    private ServiceProvider? _services;
    private ISettingsStore? _settings;

    public static ServiceProvider ConfigureServices(ISettingsStore settings, KeepShellLogging? logging = null)
    {
        var services = new ServiceCollection();
        services.AddKeepShell();
        services.AddSingleton(settings);
        if (logging != null) services.AddKeepShellLogging(logging);
        else services.AddLogging();
        services.AddSingleton<ThemeSelectionViewModel>();
        services.AddSingleton<PreferencesViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<MonitorShellViewModel>();
        services.AddSingleton<AgentCommand>();
        services.AddSingleton<MonitorSession>();
        services.AddSingleton<MonitorFeed>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            base.OnStartup(e);
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeepPC");
            _logging = KeepShellLogging.Bootstrap(new() { LogsDirectory = Path.Combine(directory, "logs"), FileNamePrefix = "keeppc-" });
            GalleryArguments? gallery = null;
            int seconds = 0;
            if (e.Args is ["--gallery", var input, var output, ..])
                gallery = GalleryArguments.Parse(e.Args.Skip(3), new GalleryDefaults
                {
                    Directory = output,
                    Themes = ["dark", "light"],
                    Width = 670,
                    Height = 830
                }, (pages, _) => pages);
            else if (e.Args is ["--measure", var duration, _] && (!int.TryParse(duration, out seconds) || seconds <= 0))
                throw new ArgumentException("Укажите длительность замера в секундах.");

            _settings = new SettingsStore(gallery != null || seconds > 0
                ? Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())
                : Path.Combine(directory, "monitor.toml"));
            ThemeManager.Register(ThemeManager.DefaultLight);
            ThemeManager.Register(ThemeManager.DefaultDark);
            ThemeManager.RegisterModules(typeof(App).Assembly);
            ThemeManager.Apply(_settings.GetStringValue(ThemeManager.SettingsKeyName) ?? ThemeManager.DefaultDark.Key);
            FontScaleManager.Initialize(gallery?.FontScale ?? _settings.GetDouble(PreferencesViewModel.ScaleKey, FontScaleManager.DefaultScale));
            ViewLocator.InstallIntoApplication();
            _services = ConfigureServices(_settings, _logging);
            _settings.WriteFailed += OnWriteFailed;
            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            if (gallery != null)
            {
                var host = new MonitorGallery(window, _services.GetRequiredService<MonitorShellViewModel>(), e.Args[1]);
                Shutdown(await GalleryRunner.RunAsync(host, gallery));
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Start(remember: seconds == 0);
            if (seconds > 0) await MeasureAsync(window, seconds, e.Args[2]);
        }
        catch (Exception ex)
        {
            _logging?.CreateLogger<App>().LogError(ex, "Ошибка запуска KeepPC");
            Console.Error.WriteLine(ex);
            if (e.Args.Length == 0) MessageBox.Show("Не удалось открыть монитор. Подробности в журнале KeepPC.", "KeepPC");
            Shutdown(1);
        }
    }

    private void OnWriteFailed(object? sender, SettingsWriteFailedEventArgs e)
    {
        _logging?.CreateLogger<App>().LogWarning(e.Exception, "Не удалось записать настройки");
        _services?.GetRequiredService<IUiDispatcher>().Invoke(_services.GetRequiredService<MonitorShellViewModel>().SettingsFailed);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _settings?.Close();
        if (_settings != null) _settings.WriteFailed -= OnWriteFailed;
        _services?.Dispose();
        _logging?.Dispose();
        base.OnExit(e);
    }

    private async Task MeasureAsync(MainWindow window, int seconds, string file)
    {
        var processes = Process.GetProcessesByName("Taskmgr").Append(Process.GetCurrentProcess()).ToArray();
        try
        {
            var start = Stopwatch.GetTimestamp();
            var cpu = processes.Select(p => p.TotalProcessorTime).ToArray();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            var results = processes.Select((p, index) =>
            {
                p.Refresh();
                return new
                {
                    p.ProcessName,
                    CpuPct = Math.Round((p.TotalProcessorTime - cpu[index]).TotalSeconds * 100 / elapsed / Environment.ProcessorCount, 3),
                    PrivateMb = Math.Round(p.PrivateMemorySize64 / 1048576d, 1),
                    WorkingSetMb = Math.Round(p.WorkingSet64 / 1048576d, 1)
                };
            });
            using var stream = new FileStream(file, FileMode.CreateNew);
            JsonSerializer.Serialize(stream, new { elapsed, window.LastSequence, results });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
            if (window.IsVisible) window.Close();
        }
    }
}
