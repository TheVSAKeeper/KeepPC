using System.Globalization;
using System.Text.Json;
using KeepPC.Cli.Formatting;
using KeepPC.Monitor;

namespace KeepPC.Cli;

internal static class ArchiveCommand
{
    internal static int Run(string[] args, HistoryArchive archive)
    {
        bool json = false;
        DateOnly? date = null;
        string? sample = null, minute = null;
        for (int i = 1; i < args.Length; i++)
        {
            var flag = args[i];
            if (flag == "--archive") continue;
            if (flag is "--json" or "-j")
            {
                json = true;
                continue;
            }
            if (sample != null || minute != null || date != null || ++i == args.Length)
                throw new ArgumentException("Для архива выберите один параметр со значением: --day, --minute или --sample.", nameof(args));
            switch (flag)
            {
                case "--day" when DateOnly.TryParseExact(args[i], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day):
                    date = day;
                    break;
                case "--sample": sample = args[i]; break;
                case "--minute": minute = args[i]; break;
                default: throw new ArgumentException("Укажите дату в формате --day yyyy-MM-dd или ключ замера с --minute или --sample.", nameof(args));
            }
        }
        if (sample == null && minute == null)
        {
            var index = archive.List(date);
            if (json)
            {
                using var output = Console.OpenStandardOutput();
                JsonSerializer.Serialize(output, index, ReportJsonContext.Default.ArchiveMinuteArray);
            }
            else
            {
                if (index.Length == 0) Console.WriteLine("В архиве за этот период пока нет замеров.");
                foreach (var m in index)
                    Console.WriteLine($"{m.FirstUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss}   {m.Count} замеров   Пик ЦП {Cpu(m.CpuPeak)}   {m.FirstKey}");
            }
        }
        else
        {
            ArchiveSample[] data = sample == null ? archive.ReadMinute(minute!) : [archive.Find(sample)];
            if (json)
            {
                using var output = Console.OpenStandardOutput();
                if (sample == null) JsonSerializer.Serialize(output, data, ReportJsonContext.Default.ArchiveSampleArray);
                else JsonSerializer.Serialize(output, data[0], ReportJsonContext.Default.ArchiveSample);
            }
            else foreach (var point in data)
            {
                Console.WriteLine($"{point.CapturedAtUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss}   ЦП {Cpu(point.Cpu.ProcessorTimePct)}   ОЗУ {point.Memory.UsedGb:0.0} ГБ   {point.Key}");
                foreach (var p in point.Processes.OrderByDescending(p => p.CpuRate))
                    Console.WriteLine($"  {p.Pid}   {p.Name}   {Cpu(p.CpuRate)}   {p.WorkingSetMb:0.0} МиБ");
            }
        }
        if (archive.Warning != null) Console.Error.WriteLine(archive.Warning);
        return 0;
    }

    private static string Cpu(double? value) => value.HasValue ? $"{value:0.0} %" : "–";
}
