using KeepShell.Automation;
using Microsoft.Extensions.Logging;

namespace KeepPC.Wpf;

internal sealed class GalleryJournal(ILogger logger) : IGalleryJournal
{
    public void Started(int cases, int themes, string directory) =>
        logger.LogInformation("Состояний галереи {Cases}, тем {Themes}", cases, themes);

    public void CaseFailed(Exception exception, string caseName) =>
        logger.LogError(exception, "Не удалось снять состояние {CaseName}", caseName);

    public void Finished(int frames, int skipped, long elapsedMs) =>
        logger.LogInformation("Снято {Frames}, пропущено {Skipped}, время {ElapsedMs} мс", frames, skipped, elapsedMs);
}
