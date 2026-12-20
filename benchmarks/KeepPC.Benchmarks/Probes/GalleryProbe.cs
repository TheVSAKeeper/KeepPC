using System.Security.Cryptography;
using System.Text.Json;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepShell.Services.Platform;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class GalleryProbe
{
    private static string WriteSample(ProbeRun run)
    {
        string sample = run.FileName("demo.json");
        using (var file = File.Create(sample))
            JsonSerializer.Serialize(file, DemoHistory.Report(), HistoryJsonContext.Default.HistoryReport);
        return sample;
    }

    internal static async Task RunAsync(ProbeRun run)
    {
        string sample = WriteSample(run);
        foreach (var (size, scale) in new[] { ("671x828", "1.0"), ("530x620", "1.25") })
        {
            var result = await CaptureAsync(run, sample, run.FileName(size), size, scale, ["keeppc", "light"]);
            run.Record(size, result);
        }
    }

    internal static async Task StartupAsync(ProbeRun run)
    {
        string sample = WriteSample(run);
        var frames = new double[5];
        var duration = new double[frames.Length];
        string? reference = null;
        for (int i = 0; i < frames.Length; i++)
        {
            string folder = run.FileName($"start-{i + 1}");
            var started = DateTime.UtcNow;
            var result = await CaptureAsync(run, sample, folder, "530x620", "1.25", ["keeppc"], "overview");
            var image = new FileInfo(Path.Combine(folder, "overview-keeppc.png"));
            frames[i] = (image.LastWriteTimeUtc - started).TotalMilliseconds;
            duration[i] = result.ProcessMs;
            using var stream = image.OpenRead();
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            Require((reference ??= hash) == hash, "Изображение при повторном запуске изменилось.");
        }
        run.Record("overviewSha256", reference!);
        run.Timings("firstPng", frames);
        run.Timings("process", duration);
    }

    private sealed record CaptureResult(int States, double ElapsedMs, double ProcessMs, int Errors);

    private static async Task<CaptureResult> CaptureAsync(ProbeRun run, string sample, string folder, string size, string scale,
        string[] themes, string? page = null)
    {
        string[] arguments = ["--gallery", sample, folder, "--themes", string.Join(',', themes),
            "--size", size, "--font-scale", scale];
        if (page != null) arguments = [.. arguments, "--pages", page];
        var info = new SmokeStartInfo(Path.Combine(AppContext.BaseDirectory, "KeepPC.Desktop.exe"), arguments)
        {
            WorkingDirectory = run.Folder
        };
        var report = await SmokeReport.RunAsync(info, folder);
        if (!report.Succeeded || report.Checks is not { WindowClosed: true } checks)
        {
            var failed = report.Checks?.States.Where(s => !s.Passed).Select(s => $"{s.Name}/{s.Theme}") ?? [];
            throw new InvalidOperationException($"Ошибка галереи {size} ({report.FailureStage}). {string.Join(", ", failed)} " +
                $"Журнал в {Path.Combine(folder, "logs")}.", report.Error);
        }
        Require(!Directory.EnumerateDirectories(run.FileName("scratch"), "keeppc-*").Any(),
            "После закрытия галереи остался временный профиль.");
        var pages = checks.States.GroupBy(s => s.Name).ToArray();
        IEnumerable<string> expected = page != null ? [page] : GalleryPages.StandardCases.Select(c => c.Name);
        Require(pages.Select(p => p.Key).Order().SequenceEqual(expected.Order()) && pages.All(group =>
            group.Select(s => s.Theme).Order().SequenceEqual(themes.Order())),
            $"Галерея {size} неполна.");
        foreach (var state in checks.States)
            Require(state.Screenshots.Count > 0 && state.Screenshots.All(path => new FileInfo(Path.Combine(folder, path)).Length > 0),
                $"Пропущен снимок {state.Name} в размере {size}.");
        return new(checks.States.Count, checks.ElapsedMs, report.Process.ElapsedMs, checks.BindingErrors);
    }
}
