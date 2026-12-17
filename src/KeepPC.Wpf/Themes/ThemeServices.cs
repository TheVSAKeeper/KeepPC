using System.IO;
using KeepShell.Bootstrap;
using KeepShell.Services;
using KeepShell.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf.Themes;

internal static class ThemeServices
{
    public static void Register(IServiceCollection services, string directory, Func<Task<bool>> restart)
    {
        services.AddSingleton<ThemeSelectionViewModel>();
        services.AddSingleton(provider =>
        {
            var logger = provider.GetRequiredService<ILogger<ThemePackLoader>>();
            return new ThemePackLoader(Path.Combine(directory, "Themes"),
                (path, error) => logger.LogWarning(error, "Пропущен пакет темы {Path}", path));
        });
        services.AddSingleton(new ThemePackCatalog(new Uri("https://github.com/TheVSAKeeper/KeepShell.Themes/releases/latest/download/themes.json")));
        services.AddSingleton<ThemePackUpdateService>();
        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<ThemePacksViewModel>(provider, restart));
        services.AddSingleton<WindowsTheme>();
    }

    public static async Task CheckAsync(IServiceProvider services, CancellationToken token)
    {
        var updates = services.GetRequiredService<ThemePackUpdateService>();
        var themes = services.GetRequiredService<ThemePacksViewModel>();
        var toasts = services.GetRequiredService<ToastHostViewModel>();
        var logger = services.GetRequiredService<ILogger<ThemePackUpdateService>>();
        try
        {
            var result = await Task.Run(() => updates.CheckOnStartupAsync(token), token);
            if (token.IsCancellationRequested) return;
            if (result.RestartRequired)
                toasts.Show("Для применения обновлённых тем перезапустите KeepPC.", "Перезапустить",
                    () => themes.RestartAppCommand.Execute(null));
            else if (result.AvailableUpdates.Count > 0)
                toasts.Show($"Доступны обновления тем: {result.AvailableUpdates.Count}.", "Открыть каталог",
                    () => themes.OpenCatalogCommand.Execute(null));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogWarning(ex, "Не удалось проверить обновления тем"); }
    }
}
