using System.Text.Json;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class GalleryProbe
{
    internal static Task RunAsync(ProbeRun run)
    {
        string sample = run.FileName("demo.json");
        using (var file = File.Create(sample))
            JsonSerializer.Serialize(file, DemoHistory.Report(), HistoryJsonContext.Default.HistoryReport);
        Capture(run, sample, "671x828", "1.0");
        Capture(run, sample, "530x620", "1.25");
        return Task.CompletedTask;
    }

    private static void Capture(ProbeRun run, string sample, string size, string scale)
    {
        string folder = run.FileName(size);
        var themes = new[] { "keeppc", "light" };
        int exitCode = PrivateDesktop.Run("KeepPC.Desktop.exe", run.Folder, "--gallery", sample, folder,
            "--themes", string.Join(',', themes), "--size", size, "--font-scale", scale);
        Require(exitCode == 0, $"Не удалось получить галерею {size}.");
        using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "smoke-checks.json")));
        var summary = report.RootElement;
        var states = summary.GetProperty("states").EnumerateArray().ToArray();
        run.Record(size, new
        {
            States = states.Length,
            ElapsedMs = summary.GetProperty("elapsedMs").GetDouble(),
            Errors = summary.GetProperty("bindingErrors").GetInt32()
        });
        Require(summary.GetProperty("windowClosed").GetBoolean() &&
            summary.GetProperty("bindingErrors").GetInt32() == 0 && summary.GetProperty("unopenedPages").GetArrayLength() == 0,
            $"Проверьте отчёт о запуске галереи {size}.");
        var pages = states.GroupBy(s => s.GetProperty("name").GetString()).ToArray();
        Require(pages.Length > 0 && pages.All(page =>
            page.Select(s => s.GetProperty("theme").GetString()).Order().SequenceEqual(themes.Order())),
            $"Галерея {size} неполна.");
        foreach (var state in states)
        {
            var images = state.GetProperty("screenshots").EnumerateArray().ToArray();
            Require(state.GetProperty("passed").GetBoolean() && images.Length > 0 &&
                images.All(path => new FileInfo(Path.Combine(folder, path.GetString()!)) is { Exists: true, Length: > 0 }),
                $"Пропущен снимок {state.GetProperty("name")} в размере {size}.");
        }
    }
}
