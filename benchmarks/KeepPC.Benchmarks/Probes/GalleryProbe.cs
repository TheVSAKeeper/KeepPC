using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using KeepPC.Monitor;
using KeepPC.Wpf;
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

    internal static Task RunAsync(ProbeRun run)
    {
        string sample = WriteSample(run);
        foreach (var (size, scale) in new[] { ("671x828", "1.0"), ("530x620", "1.25") })
        {
            var result = Capture(run, sample, run.FileName(size), size, scale, ["keeppc", "light"]);
            run.Record(size, result);
        }
        return Task.CompletedTask;
    }

    internal static Task StartupAsync(ProbeRun run)
    {
        string sample = WriteSample(run);
        var frames = new double[5];
        var duration = new double[frames.Length];
        string? reference = null;
        for (int i = 0; i < frames.Length; i++)
        {
            string folder = run.FileName($"start-{i + 1}");
            var started = DateTime.UtcNow;
            var result = Capture(run, sample, folder, "530x620", "1.25", ["keeppc"], "overview");
            var image = new FileInfo(Path.Combine(folder, "overview-keeppc.png"));
            frames[i] = (image.LastWriteTimeUtc - started).TotalMilliseconds;
            duration[i] = result.ProcessMs;
            using var stream = image.OpenRead();
            string hash = Convert.ToHexString(SHA256.HashData(stream));
            Require((reference ??= hash) == hash, "Изображение при повторном запуске изменилось.");
        }
        run.Record("overviewSha256", reference!);
        run.Timings("firstPng", frames);
        run.Timings("process", duration);
        return Task.CompletedTask;
    }

    private sealed record CaptureResult(int States, double ElapsedMs, double ProcessMs, int Errors);

    private static CaptureResult Capture(ProbeRun run, string sample, string folder, string size, string scale,
        string[] themes, string? page = null)
    {
        string[] arguments = ["--gallery", sample, folder, "--themes", string.Join(',', themes),
            "--size", size, "--font-scale", scale];
        if (page != null) arguments = [.. arguments, "--pages", page];
        long start = Stopwatch.GetTimestamp();
        int exitCode = PrivateDesktop.Run("KeepPC.Desktop.exe", run.Folder, arguments);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Require(exitCode == 0, $"Не удалось получить галерею {size}.");
        using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "smoke-checks.json")));
        var summary = report.RootElement;
        var states = summary.GetProperty("states").EnumerateArray().ToArray();
        int errors = summary.GetProperty("bindingErrors").GetInt32();
        Require(summary.GetProperty("windowClosed").GetBoolean() && errors == 0 &&
            summary.GetProperty("unopenedPages").GetArrayLength() == 0,
            $"Проверьте отчёт о запуске галереи {size}.");
        var pages = states.GroupBy(s => s.GetProperty("name").GetString()).ToArray();
        IEnumerable<string> expected = page != null ? [page] : GalleryPages.StandardCases.Select(c => c.Name);
        Require(pages.Select(p => p.Key).Order().SequenceEqual(expected.Order()) && pages.All(group =>
            group.Select(s => s.GetProperty("theme").GetString()).Order().SequenceEqual(themes.Order())),
            $"Галерея {size} неполна.");
        foreach (var state in states)
        {
            var images = state.GetProperty("screenshots").EnumerateArray().ToArray();
            Require(state.GetProperty("passed").GetBoolean() && images.Length > 0 &&
                images.All(path => new FileInfo(Path.Combine(folder, path.GetString()!)) is { Exists: true, Length: > 0 }),
                $"Пропущен снимок {state.GetProperty("name")} в размере {size}.");
        }
        return new(states.Length, summary.GetProperty("elapsedMs").GetDouble(), elapsed, errors);
    }
}
