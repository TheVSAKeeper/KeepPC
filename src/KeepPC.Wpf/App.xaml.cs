using KeepShell.Updates;
using KeepShell.Updates.Wpf;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using KeepPC.Monitor;
using KeepPC.Updates;
using KeepPC.Wpf.ViewModels;
using KeepShell.Automation;
using KeepShell.Bootstrap;
using KeepShell.Diagnostics;
using KeepShell.Services;
using KeepShell.Services.Platform;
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
    private DirectoryInfo? _temporaryProfile;
    private readonly CancellationTokenSource _themeStop = new();
    private bool _restartForThemes;

    public static ServiceProvider ConfigureServices(ISettingsStore settings, KeepShellLogging? logging = null,
        IUpdateCoordinator? preview = null)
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
        if (preview is GalleryUpdates gallery)
            environment = new UpdateEnvironment(environment.Kind, environment.SelfContained, gallery.InstalledVersion,
                environment.RuntimeMajor, environment.ExecutablePath, environment.Architecture);
        ProductInstallation.FromDesktop(environment.ExecutablePath).Register(services, environment);
        if (preview != null) services.AddSingleton(preview);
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
        Themes.ThemeServices.Register(services, Path.GetDirectoryName(settings.FilePath) ?? AppContext.BaseDirectory,
            () => Task.FromResult(Current is App app && app.RequestThemeRestart()));
        services.AddSingleton<PreferencesViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ProcessesViewModel>();
        services.AddSingleton<MonitorShellViewModel>();
        services.AddSingleton<AgentCommand>();
        services.AddSingleton(_ => new MonitorSession
        {
            UsageDirectory = Path.Combine(new InstallationPaths(environment.ExecutablePath).Data, "usage"),
            Archive = new(Path.Combine(new InstallationPaths(environment.ExecutablePath).Data, "archive"))
        });
        services.AddSingleton(provider =>
        {
            using var process = Process.GetCurrentProcess();
            var history = Path.Combine(new InstallationPaths(environment.ExecutablePath).Update, $"history-{process.SessionId}.json");
            return ActivatorUtilities.CreateInstance<MonitorFeed>(provider, history);
        });
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    internal static void RegisterThemes()
    {
        Themes.WindowsTheme.Register();
        ThemeManager.Register(ThemeManager.DefaultLight);
        ThemeManager.Register(ThemeManager.DefaultDark);
        ThemeManager.RegisterModules(typeof(App).Assembly);
        ThemeManager.Changed += Themes.ChartPalette.Apply;
    }

    internal static void InitializePresentation(IServiceProvider services, ISettingsStore settings, double? scale)
    {
        var loader = services.GetRequiredService<ThemePackLoader>();
        var startupTheme = loader.Restore(settings) ?? PreferencesViewModel.DefaultTheme;
        loader.RegisterInstalled();
        ThemeManager.Apply(startupTheme);
        FontScaleManager.Initialize(scale ?? settings.GetDouble(PreferencesViewModel.ScaleKey, FontScaleManager.DefaultScale));
        ViewLocator.InstallIntoApplication();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        var started = Stopwatch.GetTimestamp();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            base.OnStartup(e);
            RegisterThemes();
            GalleryArguments? gallery = null;
            int seconds = 0;
            if (e.Args is ["--gallery", _, var output, ..])
                gallery = GalleryArguments.Parse(e.Args.Skip(3), new GalleryDefaults
                {
                    Directory = output,
                    Themes = ThemeManager.Themes.Select(theme => theme.Key).ToArray(),
                    Width = 670,
                    Height = 830
                }, GalleryPages.Resolve);
            else if (e.Args is ["--measure", var duration, _] && (!int.TryParse(duration, out seconds) || seconds <= 0))
                throw new ArgumentException("Укажите длительность замера в секундах.", nameof(e));

            if (gallery != null || seconds > 0)
                _temporaryProfile = Directory.CreateTempSubdirectory("keeppc-");
            Exception? startupError = null;
            var directory = _temporaryProfile?.FullName;
            if (directory == null)
            {
                var assembly = typeof(App).Assembly;
                using var compressed = assembly.GetManifestResourceStream(ProductInstallation.CliAsset + ".br");
                using var cli = compressed == null ? assembly.GetManifestResourceStream(ProductInstallation.CliAsset)
                    : new BrotliStream(compressed, CompressionMode.Decompress, leaveOpen: true);
                try { directory = BundledCli.PrepareStartup(Environment.ProcessPath!, cli).Data; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException ||
                    compressed != null && ex is InvalidOperationException)
                {
                    startupError = ex;
                    directory = new InstallationPaths(Environment.ProcessPath!).Data;
                }
            }
            _logging = KeepShellLogging.Bootstrap(new() { LogsDirectory = Path.Combine(gallery?.Directory ?? directory, "logs"), FileNamePrefix = "keeppc-" });
            if (startupError != null) _logging.CreateLogger<App>().LogError(startupError, "Не удалось распаковать CLI");
            _settings = new SettingsStore(Path.Combine(directory, "monitor.toml"));
            if (AdministratorStart.ShouldRequest(_settings.GetBool("wpf.window.startElevated"), AdministratorStart.IsElevated, e.Args)
                && AdministratorStart.TryStart(ex => _logging.CreateLogger<App>().LogWarning(ex, "Недоступен запуск от имени администратора")))
            {
                Shutdown();
                return;
            }
            var preview = gallery != null ? new GalleryUpdates() : null;
            _services = ConfigureServices(_settings, _logging, preview);
            if (gallery != null) _services.GetRequiredService<PreferencesViewModel>().IsAdministrator = false;
            InitializePresentation(_services, _settings, gallery?.FontScale);
            if (gallery == null && seconds == 0)
                new GlobalExceptionHandlers(() => _services.GetRequiredService<ErrorReportService>(),
                    _services.GetRequiredService<UnhandledExceptionJournal>()).Attach(this);
            _settings.WriteFailed += OnWriteFailed;
            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            var banner = _services.GetRequiredService<UpdateBannerModel>();
            banner.RestartRequested += (_, _) => RestartToUpdate(window);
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
                var host = new MonitorGallery(window, _services.GetRequiredService<MonitorShellViewModel>(), e.Args[1],
                    gallery.Pages, preview!);
                Shutdown(await GalleryRunner.RunAsync(host, gallery, new GalleryJournal(_logging.CreateLogger<GalleryJournal>())));
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Closed += (_, _) => _logging.CreateLogger<App>().LogInformation("Окно KeepPC закрыто");
            if (seconds == 0)
            {
                _services.GetRequiredService<PreferencesViewModel>().AdministratorRestartRequested += RestartAsAdministrator;
                var environment = _services.GetRequiredService<IUpdateEnvironment>();
                if (environment.Kind == UpdateKind.Directory)
                {
                    _installer = _services.GetRequiredService<ComponentInstaller>();
                    try { _session = _installer.OpenSession(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logging.CreateLogger<App>().LogWarning(ex, "Не удалось открыть сеанс обновления");
                    }
                }
                window.ContentRendered += FinalizeInstallation;
            }
            window.Start(remember: seconds == 0);
            if (seconds == 0)
            {
                _services.GetRequiredService<Themes.WindowsTheme>();
                await Themes.ThemeServices.CheckAsync(_services, _themeStop.Token);
            }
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

    private void RestartAsAdministrator(object? sender, EventArgs e)
    {
        if (_services == null || AdministratorStart.IsElevated || MainWindow == null) return;
        var dialogs = _services.GetRequiredService<IDialogService>();
        if (_services.GetRequiredService<IUpdateCoordinator>().PreparedUpdate != null)
        {
            dialogs.Error("Перезапуск KeepPC", "Сначала установите подготовленное обновление.");
            return;
        }
        if (!dialogs.Confirm("Перезапустить от имени администратора?",
            "История собственного сборщика будет очищена. Сохраните нужные замеры перед перезапуском.")) return;
        _settings?.Flush();
        if (AdministratorStart.TryStart(ex =>
        {
            _logging?.CreateLogger<App>().LogWarning(ex, "Ошибка запуска от имени администратора");
            dialogs.Error("Перезапуск KeepPC", "Не удалось запустить KeepPC от имени администратора. Текущее окно останется открытым.");
        })) MainWindow.Close();
    }

    private void RestartToUpdate(Window window)
    {
        try
        {
            if (_session != null && _installer != null)
            {
                if (_installer.HasOtherOpenSessions(_session))
                    _services?.GetRequiredService<ToastHostViewModel>().Show(
                        "Закройте остальные окна KeepPC и повторите перезапуск. Обновление сохранено.", StatusSeverity.Error);
                else window.Close();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging?.CreateLogger<App>().LogWarning(ex, "Не удалось проверить открытые окна KeepPC");
        }
        _services?.GetRequiredService<ToastHostViewModel>().Show(
            "Не удалось проверить открытые окна. Обновление сохранено. Повторите попытку позже.", StatusSeverity.Error);
    }

    private void FinalizeInstallation(object? sender, EventArgs e)
    {
        if (sender is Window window) window.ContentRendered -= FinalizeInstallation;
        try { BundledCli.FinalizeLegacyMigration(new InstallationPaths(Environment.ProcessPath!)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging?.CreateLogger<App>().LogWarning(ex, "Не удалось завершить перенос CLI");
        }
        try { _installer?.FinalizeInstallation(); }
        catch (Exception ex) { _logging?.CreateLogger<App>().LogWarning(ex, "Не удалось завершить очистку обновления"); }
        if (_services != null && Environment.GetCommandLineArgs().Contains(UpdateApplier.FinalizeArgument))
        {
            var shell = _services.GetRequiredService<MonitorShellViewModel>();
            var version = _services.GetRequiredService<IUpdateEnvironment>().CurrentVersion;
            shell.Toasts.Show($"KeepPC обновлён до {version.ToString(3)}", StatusSeverity.Info, null, "Что нового",
                new CommunityToolkit.Mvvm.Input.RelayCommand(() => shell.NavigateByKey("about")));
        }
    }

    private void OnWriteFailed(object? sender, SettingsWriteFailedEventArgs e)
    {
        _logging?.CreateLogger<App>().LogWarning(e.Exception, "Не удалось записать настройки");
        _services?.GetRequiredService<ToastHostViewModel>().Show(
            "Не удалось записать настройки. Проверьте доступ к папке KeepPC и повторите изменение.", StatusSeverity.Error);
    }

    private bool RequestThemeRestart()
    {
        if (_services == null || _restartForThemes || MainWindow == null) return false;
        if (!_services.GetRequiredService<IDialogService>().Confirm("Перезапустить KeepPC?",
            "История в памяти собственного сборщика будет очищена. Сохраните нужные замеры перед перезапуском.")) return false;
        _restartForThemes = true;
        MainWindow.Close();
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _themeStop.Cancel();
        _themeStop.Dispose();
        ThemeManager.Changed -= Themes.ChartPalette.Apply;
        _settings?.Close();
        if (_settings != null) _settings.WriteFailed -= OnWriteFailed;
        _session?.Dispose();
        if (e.ApplicationExitCode == 0 && _installer != null && _logging != null &&
            _services?.GetRequiredService<MonitorFeed>().CanApplyUpdate == true)
        {
            var logger = _logging.CreateLogger<App>();
            try { if (_installer.Apply(new ProcessRelauncher(_logging.LoggerFactory.CreateLogger<ProcessRelauncher>()))) _restartForThemes = false; }
            catch (Exception ex) { logger.LogError(ex, "Не удалось установить обновление KeepPC"); }
        }
        if (_restartForThemes && e.ApplicationExitCode == 0 && _services != null &&
            (Environment.ProcessPath is not { } exe || !_services.GetRequiredService<IShellLauncher>().Start(exe)))
            _services.GetRequiredService<IDialogService>().Error("Перезапуск KeepPC", "Запустите KeepPC вручную.");
        _services?.Dispose();
        _logging?.Dispose();
        try { _temporaryProfile?.Delete(recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Не удалось удалить временный профиль KeepPC. {ex.Message}");
        }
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
