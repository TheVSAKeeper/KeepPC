using System.Diagnostics;
using System.Text.Json;
using KeepPC.Cli.Formatting;
using KeepPC.Monitor;
using KeepPC.Updates;

namespace KeepPC.Cli;

internal static class MonitorCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        var command = args[0].ToLowerInvariant();
        bool collect = command == "monitor";
        if (command == "history" && args.Contains("--archive", StringComparer.Ordinal))
            return ArchiveCommand.Run(args, new HistoryArchive(Path.Combine(DataDirectory(), "archive")));
        bool record = true;
        bool json = false;
        int seconds = 5, top = 3, pid = 0, last = 0;
        int? minutes = null;
        bool wholeSession = false;
        bool processes = false, byName = false, limit = false;
        UsagePeriod usage = UsagePeriod.None;
        ProcessMetric? metric = null;
        int? count = null;
        string? sampleKey = null;
        for (int i = 1; i < args.Length; i++)
        {
            var flag = args[i];
            if (collect && flag == "--no-archive")
            {
                record = false;
                continue;
            }
            if (command == "history" && flag is "--processes" or "--by-name")
            {
                if (flag == "--processes") processes = true;
                else byName = true;
                continue;
            }
            if (collect && flag == "--whole-session")
            {
                wholeSession = true;
                continue;
            }
            if (flag is "--json" or "-j")
            {
                json = true;
                continue;
            }

            if (++i == args.Length) throw new ArgumentException($"Отсутствует значение {flag}.", nameof(args));
            var value = args[i];
            if (command == "history" && flag == "--usage")
            {
                usage = value switch
                {
                    "today" => UsagePeriod.Today,
                    "yesterday" => UsagePeriod.Yesterday,
                    "7d" => UsagePeriod.Week,
                    "30d" => UsagePeriod.Month,
                    "all" => UsagePeriod.All,
                    _ => throw new ArgumentException("Выберите период today, yesterday, 7d, 30d или all.", nameof(args))
                };
                continue;
            }
            if (command == "history" && flag == "--metric")
            {
                metric = Enum.GetValues<ProcessMetric>().FirstOrDefault(m =>
                    string.Equals(m.ToString(), value, StringComparison.OrdinalIgnoreCase));
                if (metric == ProcessMetric.None) throw new ArgumentException("Неизвестный показатель процесса.", nameof(args));
                continue;
            }
            if (!collect && flag == "--sample")
            {
                sampleKey = value;
                continue;
            }
            if (!collect && flag == "--last")
            {
                last = ParseDuration(value);
                continue;
            }
            if (!int.TryParse(value, out var number) || number <= 0)
                throw new ArgumentException($"Для {flag} требуется положительное целое число.", nameof(args));
            switch (flag)
            {
                case "--seconds" when collect: seconds = number; break;
                case "--minutes" when collect: minutes = number; break;
                case "--samples" when collect: count = number; break;
                case "--pid" when !collect: pid = number; break;
                case "--top" when !collect: top = number; limit = true; break;
                default: throw new ArgumentException($"Неизвестный параметр {flag}.", nameof(args));
            }
        }

        if (wholeSession && minutes.HasValue)
            throw new ArgumentException("Выберите либо --whole-session, либо --minutes.", nameof(args));
        if (!processes && (metric.HasValue || byName))
            throw new ArgumentException("Для выбора показателя и группировки добавьте --processes.", nameof(args));
        if (processes && limit)
            throw new ArgumentException("Для списка всех процессов уберите --top.", nameof(args));
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            stop.Cancel();
        }

        Console.CancelKeyPress += Cancel;
        try
        {
            string? directory = collect ? DataDirectory() : null;
            var session = new MonitorSession
            {
                UsageDirectory = directory == null ? null : Path.Combine(directory, "usage"),
                Archive = directory != null && record ? new(Path.Combine(directory, "archive")) : null
            };
            if (collect)
            {
                using var process = Process.GetCurrentProcess();
                var start = Stopwatch.GetTimestamp();
                var initialCpu = process.TotalProcessorTime;
                var completed = await session.RunAsync(TimeSpan.FromSeconds(seconds),
                    wholeSession ? null : TimeSpan.FromMinutes(minutes ?? 15), count, stop.Token).ConfigureAwait(false);
                var elapsed = Stopwatch.GetElapsedTime(start);
                process.Refresh();
                var cpuTime = process.TotalProcessorTime - initialCpu;
                if (session.Archive?.Warning is { } warning) await Console.Error.WriteLineAsync(warning).ConfigureAwait(false);
                if (json)
                {
                    Console.WriteLine(ConsoleFormatter.ToJson(new MonitorSummary(completed, elapsed, cpuTime,
                        Math.Round(100 * cpuTime.TotalSeconds / elapsed.TotalSeconds / Environment.ProcessorCount, 4),
                        Math.Round(process.PrivateMemorySize64 / 1048576d, 1),
                        Math.Round(process.PeakWorkingSet64 / 1048576d, 1))));
                }
                return 0;
            }

            static void Waiting() => Console.Error.WriteLine("Ожидание подключения к сборщику. Для отмены нажмите Ctrl+C.");
            if (usage != UsagePeriod.None)
            {
                if (processes || pid != 0 || last != 0 || limit || sampleKey != null)
                    throw new ArgumentException("Для статистики приложений укажите только --usage и период.", nameof(args));
                var report = await session.ReadUsageAsync(usage, stop.Token, Waiting).ConfigureAwait(false);
                if (json) Console.WriteLine(ConsoleFormatter.ToJson(report));
                else
                {
                    if (report.Warning != null) await Console.Error.WriteLineAsync(report.Warning).ConfigureAwait(false);
                    if (report.From == null) Console.WriteLine("Нет наблюдений за этот период.");
                    else Console.WriteLine($"{report.From?.LocalDateTime:g} – {report.Until?.LocalDateTime:g}   Наблюдение {report.Observed}   Без данных о фокусе {report.Observed - report.KnownFocus}");
                    if (report.HasGaps) Console.WriteLine("В выбранном периоде есть перерывы в сборе.");
                    Console.WriteLine("Приложение   Всего   На переднем плане   В фоне   Без данных   Запуски");
                    foreach (var row in report.Rows)
                        Console.WriteLine($"{row.Name}   {row.Total}   {(row.Unknown == row.Total ? "–" : row.Foreground.ToString())}   {(row.Unknown == row.Total ? "–" : row.Background.ToString())}   {row.Unknown}   {row.Launches}");
                }
                return 0;
            }
            if (processes)
            {
                var request = new ProcessQuery(metric ?? ProcessMetric.Cpu, last, pid, byName);
                if (sampleKey != null) request = request.At(sampleKey);
                var report = await session.ReadProcessesAsync(request, stop.Token, Waiting).ConfigureAwait(false);
                if (json)
                {
                    using var output = Console.OpenStandardOutput();
                    await JsonSerializer.SerializeAsync(output, report, ReportJsonContext.Default.ProcessReport, stop.Token).ConfigureAwait(false);
                }
                else WriteStatistics(report);
                return 0;
            }
            var query = new HistoryQuery(last, top, pid);
            if (sampleKey == null && command == "history")
            {
                var batches = session.ReadBatchesAsync(query, stop.Token, Waiting);
                if (json)
                {
                    using var output = Console.OpenStandardOutput();
                    await HistoryExport.WriteAsync(output, batches, stop.Token).ConfigureAwait(false);
                }
                else
                {
                    await foreach (var batch in batches.ConfigureAwait(false)) WriteText(batch);
                }
                return 0;
            }

            var view = sampleKey == null
                ? await session.ReadPeaksAsync(query, stop.Token, Waiting).ConfigureAwait(false)
                : await session.ReadSampleAsync(query, sampleKey, stop.Token, Waiting).ConfigureAwait(false);
            if (sampleKey != null && command == "explain") view = view.Peaks();
            if (json)
            {
                using var output = Console.OpenStandardOutput();
                ConsoleFormatter.WriteHistory(output, view);
            }
            else WriteText(view);
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }

    private static string DataDirectory()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("Не удалось определить папку KeepPC.");
        var desktop = ProductInstallation.FromCli(path).Desktop;
        return new InstallationPaths(desktop ?? path).Data;
    }

    private static void WriteStatistics(ProcessReport report)
    {
        if (report.Rows.Length == 0) Console.WriteLine("За указанный период данных о процессах нет.");
        if (report.Samples.Any(sample => !sample.Available))
            Console.WriteLine("У части замеров сохранились только общие показатели.");
        Console.WriteLine($"{report.Metric} {report.Unit}   Среднее   Пик   Время пика   Всего   Замеры");
        foreach (var row in report.Rows.OrderByDescending(row => row.Peak))
        {
            string process = row.Pid.HasValue ? $"{row.Name} ({row.Pid})" : row.Name;
            string peak = row.PeakSequence is long sequence ? $"{row.PeakAtUtc:O} {report.SampleKey(sequence)}" : "н/д";
            string total = row.Total is double value ? $"{value:0.###} {report.TotalUnit}" : "н/д";
            Console.WriteLine($"{process}   {row.Average?.ToString("0.###") ?? "н/д"}   {row.Peak?.ToString("0.###") ?? "н/д"}   {peak}   {total}   {row.Measured}/{row.Observed}");
        }
    }

    private static void WriteText(HistoryReport view)
    {
        if (view.Samples.Count == 0)
            Console.WriteLine(view.LastSequence == 0 ? "Ожидается первый интервал." : "За указанный период данных нет.");
        foreach (var point in view.Samples)
        {
            if (point.PeakMetrics.Count > 0) Console.WriteLine($"Пик {string.Join(", ", point.PeakMetrics)}");
            Console.WriteLine($"{point.CapturedAtUtc:O}  CPU {point.Cpu.ProcessorTimePct?.ToString("F1") ?? "н/д"}%  RAM {point.Memory.UsedGb:F1} GB");
            if (point.Cpu.CoreTempMaxC is double maxC) Console.WriteLine($"  Core Temp max {maxC:F1} °C");
            if (point.Devices.Sensors is { } frame)
            {
                Console.WriteLine($"  Датчики {frame.CapturedAtUtc:O}{(frame.Partial ? " (часть данных недоступна)" : "")}");
                foreach (var device in frame.Devices)
                {
                    Console.WriteLine($"    {device.Name}");
                    foreach (var sensor in device.Values)
                        Console.WriteLine($"      {sensor.Name}   {sensor.Format(sensor.Value)} {sensor.Unit}");
                }
            }
            foreach (var cpu in point.TopCpu) Console.WriteLine($"  CPU {cpu.Name} ({cpu.Pid}) {cpu.CpuPct:F1}%");
            foreach (var io in point.TopIo) Console.WriteLine($"  I/O {io.Name} ({io.Pid}) R={io.ReadKbPerSec:F1} W={io.WriteKbPerSec:F1} KB/s");
            foreach (var memory in point.TopMemory) Console.WriteLine($"  Private {memory.Name} ({memory.Pid}) {memory.PrivateMemoryMb:F1} MB");
            foreach (var gpu in point.Devices.Graphics)
            {
                Console.WriteLine($"  GPU {gpu.Name ?? gpu.Id} {gpu.TemperatureC?.ToString("F1") ?? "н/д"} °C {gpu.BusyPct?.ToString("F1") ?? "н/д"}%");
                if (gpu.MemoryMhz is double mhz) Console.WriteLine($"    VRAM {mhz:F1} MHz");
                if (gpu.FanRpm is int rpm) Console.WriteLine($"    Fan {rpm} RPM");
                if (gpu.PowerPct is double power) Console.WriteLine($"    Power {power:F1}%");
            }
            Console.Write(NetworkFormatter.Format(point));
            foreach (var disk in point.PhysicalDisks)
            {
                if (disk.TemperatureC is double c) Console.WriteLine($"  {disk.Name} {c:F1} °C");
                Console.WriteLine($"  {disk.Name} {disk.MediaType} {disk.BusType} R={disk.ReadMbPerSec?.ToString("F2") ?? "н/д"} W={disk.WriteMbPerSec?.ToString("F2") ?? "н/д"} MB/s");
            }
            foreach (var anomaly in point.Anomalies) Console.WriteLine($"  {anomaly.Summary}");
        }
    }

    internal static int ParseDuration(string value)
    {
        if (value.Length >= 2 && int.TryParse(value[..^1], out int amount) && amount > 0)
        {
            var factor = value[^1] switch { 's' => 1, 'm' => 60, 'h' => 3600, _ => 0 };
            if (factor > 0 && amount <= int.MaxValue / factor) return amount * factor;
        }
        throw new ArgumentException("Укажите период в секундах, минутах или часах, например --last 5m.", nameof(value));
    }
}
