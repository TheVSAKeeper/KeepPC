using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using KeepPC.Monitor;
using KeepPC.Updates;
using KeepPC.Wpf.ViewModels;
using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Diagnostics;
using KeepShell.Services;
using KeepShell.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

public partial class App : Application
{
    private KeepShellLogging? _logging;
    private ServiceProvider? _services;
    private ComponentInstaller? _installer;
    private IDisposable? _session;
    private ISettingsStore? _settings;

    public static ServiceProvider ConfigureServices(ISettingsStore settings, KeepShellLogging? logging = null)
    {
        var services = new ServiceCollection();
        services.AddKeepShell();
        services.AddSingleton(settings);
        if (logging != null) services.AddKeepShellLogging(logging);
        else
        {
            services.AddLogging();
            services.AddSingleton<WpfLogSink>();
            services.AddSingleton<KeepShellLoggingOptions>();
        }
        services.AddKeepShellToasts();
        services.AddKeepShellUpdateSettings();
        var environment = UpdateEnvironment.FromAssembly(typeof(App).Assembly);
        ProductInstallation.FromDesktop(environment.ExecutablePath).Register(services, environment);
        services.AddSingleton<UpdateBannerModel>();
        services.AddSingleton<UpdatePreferences>();
        services.AddSingleton(new ErrorReportOptions { IssueRepo = () => string.Empty, LogFileGlobs = ["keeppc-*.log"] });
        services.AddSingleton<ErrorReportService>();
        services.AddKeepShellDiagnostics(new DiagnosticsOptions
        {
            AppName = "KeepPC",
            DataDirectory = Path.GetDirectoryName(settings.FilePath) ?? AppContext.BaseDirectory
        });
        services.AddSingleton<UnhandledExceptionJournal>();
        services.AddSingleton<IDiagnosticsBundleSource, MonitorBundleSource>();
        services.AddSingleton<IDiagnosticsCard, CollectorCard>();
        services.AddSingleton<LogsViewModel>();
        services.AddSingleton(typeof(DeferredPage<>));
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<ThemeSelectionViewModel>();
        services.AddSingleton<PreferencesViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ProcessesViewModel>();
        services.AddSingleton<MonitorShellViewModel>();
        services.AddSingleton<AgentCommand>();
        services.AddSingleton<MonitorSession>();
        services.AddSingleton<MonitorFeed>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        var started = Stopwatch.GetTimestamp();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            base.OnStartup(e);
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeepPC");
            _logging = KeepShellLogging.Bootstrap(new() { LogsDirectory = Path.Combine(directory, "logs"), FileNamePrefix = "keeppc-" });
            using (var cli = typeof(App).Assembly.GetManifestResourceStream(ProductInstallation.CliAsset))
            {
                if (cli != null)
                {
                    try { BundledCli.Install(Environment.ProcessPath!, cli); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logging.CreateLogger<App>().LogError(ex, "Не удалось распаковать CLI");
                        if (e.Args.Length == 0)
                            MessageBox.Show("Не удалось сохранить keeppc.exe. Перенесите KeepPC в отдельную папку с правом записи и запустите снова.", "KeepPC");
                        Shutdown(1);
                        return;
                    }
                }
            }
            ThemeManager.Register(ThemeManager.DefaultLight);
            ThemeManager.Register(ThemeManager.DefaultDark);
            ThemeManager.RegisterModules(typeof(App).Assembly);
            ThemeManager.Changed += Themes.ChartPalette.Apply;
            GalleryArguments? gallery = null;
            int seconds = 0;
            if (e.Args is ["--gallery", _, var output, ..])
                gallery = GalleryArguments.Parse(e.Args.Skip(3), new GalleryDefaults
                {
                    Directory = output,
                    Themes = ThemeManager.Themes.Select(theme => theme.Key).ToArray(),
                    Width = 670,
                    Height = 830
                }, (pages, _) => pages);
            else if (e.Args is ["--measure", var duration, _] && (!int.TryParse(duration, out seconds) || seconds <= 0))
                throw new ArgumentException("Укажите длительность замера в секундах.", nameof(e));

            _settings = new SettingsStore(gallery != null || seconds > 0
                ? Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())
                : Path.Combine(directory, "monitor.toml"));
            ThemeManager.Apply(ThemeManager.Find(_settings.GetStringValue(ThemeManager.SettingsKeyName))?.Key ?? PreferencesViewModel.DefaultTheme);
            FontScaleManager.Initialize(gallery?.FontScale ?? _settings.GetDouble(PreferencesViewModel.ScaleKey, FontScaleManager.DefaultScale));
            ViewLocator.InstallIntoApplication();
            _services = ConfigureServices(_settings, _logging);
            if (gallery == null && seconds == 0)
                new GlobalExceptionHandlers(() => _services.GetRequiredService<ErrorReportService>(),
                    _services.GetRequiredService<UnhandledExceptionJournal>()).Attach(this);
            _settings.WriteFailed += OnWriteFailed;
            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            _logging.CreateLogger<App>().LogInformation("Запущен монитор KeepPC");
            window.ContentRendered += ReportFirstFrame;
            void ReportFirstFrame(object? sender, EventArgs args)
            {
                window.ContentRendered -= ReportFirstFrame;
                _services.GetRequiredService<PerformanceMonitor>().ReportStartup(Stopwatch.GetElapsedTime(started));
                _services.GetRequiredService<DiagnosticsCollector>().CaptureMachine(window);
            }
            if (gallery != null)
            {
                var host = new MonitorGallery(window, _services.GetRequiredService<MonitorShellViewModel>(), e.Args[1]);
                Shutdown(await GalleryRunner.RunAsync(host, gallery));
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (seconds == 0)
            {
                var environment = _services.GetRequiredService<IUpdateEnvironment>();
                if (environment.Kind == UpdateKind.Directory)
                {
                    _installer = _services.GetRequiredService<ComponentInstaller>();
                    try { _session = _installer.OpenSession(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logging.CreateLogger<App>().LogWarning(ex, "Не удалось открыть сеанс обновления");
                    }
                    window.ContentRendered += FinalizeInstallation;
                }
            }
            window.Start(remember: seconds == 0);
            if (seconds > 0) await MeasureAsync(window, seconds, e.Args[2]);
        }
        catch (Exception ex)
        {
            _logging?.CreateLogger<App>().LogError(ex, "Ошибка запуска KeepPC");
            await Console.Error.WriteLineAsync(ex.ToString());
            if (e.Args.Length == 0) MessageBox.Show("Не удалось открыть монитор. Подробности в журнале KeepPC.", "KeepPC");
            Shutdown(1);
        }
    }

    private void FinalizeInstallation(object? sender, EventArgs e)
    {
        if (sender is Window window) window.ContentRendered -= FinalizeInstallation;
        try { _installer?.FinalizeInstallation(); }
        catch (Exception ex) { _logging?.CreateLogger<App>().LogWarning(ex, "Не удалось завершить очистку обновления"); }
    }

    private void OnWriteFailed(object? sender, SettingsWriteFailedEventArgs e)
    {
        _logging?.CreateLogger<App>().LogWarning(e.Exception, "Не удалось записать настройки");
        _services?.GetRequiredService<ToastHostViewModel>().Show(
            "Не удалось записать настройки. Проверьте доступ к папке KeepPC и повторите изменение.", StatusSeverity.Error);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.Changed -= Themes.ChartPalette.Apply;
        _settings?.Close();
        if (_settings != null) _settings.WriteFailed -= OnWriteFailed;
        _session?.Dispose();
        if (e.ApplicationExitCode == 0 && _installer != null && _logging != null)
        {
            var logger = _logging.CreateLogger<App>();
            try { _installer.Apply(new ProcessRelauncher(_logging.LoggerFactory.CreateLogger<ProcessRelauncher>())); }
            catch (Exception ex) { logger.LogError(ex, "Не удалось установить обновление KeepPC"); }
        }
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
            await JsonSerializer.SerializeAsync(stream, new { elapsed, window.LastSequence, results });
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(ex.ToString());
            Shutdown(1);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
            if (window.IsVisible) window.Close();
        }
    }
}
