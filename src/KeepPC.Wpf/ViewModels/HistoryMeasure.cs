using KeepPC.Monitor;
using KeepPC.Wpf.Themes;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed record HistoryMeasure(ProcessMetric Key, string Title, PackIconLucideKind Icon, string Brush)
{
    internal static readonly HistoryMeasure[] All =
    [
        new(ProcessMetric.Cpu, "ЦП", PackIconLucideKind.Cpu, ChartPalette.Cpu),
        new(ProcessMetric.WorkingSet, "ОЗУ", PackIconLucideKind.MemoryStick, ChartPalette.Memory),
        new(ProcessMetric.Private, "Частная память", PackIconLucideKind.Lock, ChartPalette.Memory),
        new(ProcessMetric.Gpu, "ГП", PackIconLucideKind.Gpu, ChartPalette.Graphics),
        new(ProcessMetric.Disk, "Диск", PackIconLucideKind.HardDrive, ChartPalette.Disk),
        new(ProcessMetric.Network, "Сеть", PackIconLucideKind.ArrowUpDown, ChartPalette.Receive),
        new(ProcessMetric.Receive, "Приём", PackIconLucideKind.ArrowDown, ChartPalette.Receive),
        new(ProcessMetric.Send, "Отправка", PackIconLucideKind.ArrowUp, ChartPalette.Send),
        new(ProcessMetric.Read, "Чтение", PackIconLucideKind.ArrowDownToLine, ChartPalette.Disk),
        new(ProcessMetric.Write, "Запись", PackIconLucideKind.ArrowUpFromLine, ChartPalette.Disk),
        new(ProcessMetric.Threads, "Потоки", PackIconLucideKind.Network, ChartPalette.Cpu),
        new(ProcessMetric.Handles, "Дескрипторы", PackIconLucideKind.Cable, ChartPalette.Memory)
    ];

    public string Hint => Key switch
    {
        ProcessMetric.Gpu => "Загрузка самого занятого движка среди выбранных процессов",
        ProcessMetric.Disk => "Суммарная скорость дисковых операций процесса",
        ProcessMetric.Read or ProcessMetric.Write => "Весь ввод-вывод процесса, включая сеть и устройства",
        ProcessMetric.WorkingSet => "Рабочий набор процесса",
        ProcessMetric.Network => "Приём и отправка. Трафик посредников может повторять трафик приложений",
        _ => Title
    };

    internal bool Network => Key is ProcessMetric.Network or ProcessMetric.Receive or ProcessMetric.Send;

    internal string Format(double? reading)
    {
        if (reading is not double value) return "–";
        return Key switch
        {
            ProcessMetric.Cpu or ProcessMetric.Gpu => value is > 0 and < 0.05 ? "<0,1 %" : $"{value:0.0} %",
            ProcessMetric.WorkingSet or ProcessMetric.Private => Size(value * 1048576),
            ProcessMetric.Disk => ProcessRate.Bytes(value),
            ProcessMetric.Read or ProcessMetric.Write => ProcessRate.Bytes(value * 1024),
            ProcessMetric.Network or ProcessMetric.Receive or ProcessMetric.Send => Metric.Speed(value),
            _ => $"{value:0.#}"
        };
    }

    internal string Total(double? total) => total is not double n ? "–" :
        Key != ProcessMetric.Cpu ? Size(n) : n switch
        {
            >= 3600 => $"{(int)(n / 3600)} ч {(int)(n / 60) % 60} мин",
            >= 60 => $"{(int)(n / 60)} мин {(int)n % 60} с",
            > 0 and < 0.001 => "<1 мс",
            > 0 and < 1 => $"{n * 1000:0} мс",
            _ => $"{n:0.0} с"
        };

    private static string Size(double bytes) => bytes switch
    {
        >= 1099511627776 => $"{bytes / 1099511627776:0.0} ТБ",
        >= 1073741824 => $"{bytes / 1073741824:0.0} ГБ",
        >= 1048576 => $"{bytes / 1048576:0.0} МБ",
        >= 1024 => $"{bytes / 1024:0.0} КБ",
        _ => $"{bytes:0} Б"
    };
}

public sealed record HistoryDuration(int Seconds, string Title)
{
    public PackIconLucideKind Icon => Seconds == 0 ? PackIconLucideKind.History : PackIconLucideKind.Timer;
    internal static readonly HistoryDuration[] All =
    [
        new(0, "Всё время"), new(60, "1 мин"), new(300, "5 мин"), new(900, "15 мин"),
        new(1800, "30 мин"), new(3600, "60 мин")
    ];
}
