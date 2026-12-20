using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal sealed record PlotMode(string Title, Func<HistoryPoint, double?> Read, Func<double?, string> Format,
    bool Split = false, bool Overview = false, string Key = "overview", Func<HistoryPoint, double?>? Limit = null);

internal sealed record ResourceField(string Key, string Title, Func<HistoryPoint, string?> Value, bool DefaultVisible = true)
{
    internal bool NetworkRate => Key is "receive" or "send" or "sum";
    internal string ShortTitle => Key switch
    {
        "temperature" => "Темп.",
        "vramClock" => "Част. памяти",
        "dedicated" => "Выделенная",
        "shared" => "Общая",
        "paged" => "Выгр. пул",
        "nonpaged" => "Невыгр. пул",
        "response" => "Отклик",
        "writes" => "Запись стр.",
        "logical" => "Логич. ЦП",
        "link" => "Скорость",
        "sum" => "Сумма",
        "uptime" => "Работает",
        "cache" => "Кеш",
        _ => Title
    };

    internal Func<HistoryPoint, double?>? ReadMb { get; init; }

    internal ResourceCard Card(HistoryPoint point, string? primaryValue)
    {
        var value = primaryValue ?? Value(point) ?? Metric.Number(null);
        var display = ReadMb?.Invoke(point) is >= 1024 and double mb ? $"{mb / 1024:0.00} ГБ" : null;
        return new(Title, value, Primary: primaryValue != null, ShortTitle: ShortTitle, DisplayValue: display,
            Compact: Key is "uptime" or "read" or "write" or "transfer" or "link",
            Descriptive: Key is "adapter" or "model" or "ipv4" or "type" or "medium" or "bus")
        { RateKey = NetworkRate ? Key : null };
    }
}

internal sealed class ResourceFields
{
    public List<PlotMode> Modes { get; } = [];
    public List<ResourceField> Cards { get; } = [];

    public ResourceFields(Metric metric)
    {
        static string Percent(double? value) => value.HasValue ? $"{value:0.0} %" : "–";
        static string Rate(double? value) => ProcessRate.Bytes(value * 1048576);
        void Field(string key, string title, Func<HistoryPoint, double?> read, string unit, bool visible = true,
            bool plot = true, Func<double?, string>? format = null, Func<HistoryPoint, double?>? limit = null)
        {
            format ??= v => v == null ? Metric.Number(null) : key switch
            {
                "processes" or "threads" or "handles" or "logical" or "cores" or "sockets" => v.Value.ToString("N0"),
                "queue" => v.Value.ToString("0.00"),
                "response" => $"{v:0.00} {unit}",
                _ => $"{Metric.Number(v)} {unit}".TrimEnd()
            };
            Cards.Add(new(key, title, p => format(read(p)), visible) { ReadMb = unit == "МБ" ? read : null });
            if (unit == "%") limit = _ => 100;
            if (plot) Modes.Add(new(title, read, format, Key: key, Limit: limit));
        }

        if (metric.Kind == ResourceKind.Cpu) Modes.Add(new("По ЦП", metric.Read, Percent, Split: true, Key: "processors"));
        Modes.Add(new("Общий", metric.Read, metric.Send == null ? Percent : Metric.Speed, Overview: true));
        switch (metric.Kind)
        {
            case ResourceKind.Cpu:
                Field("load", "Загрузка", metric.Read, "%", true, false);
                Field("frequency", "Частота", p => p.Cpu.FrequencyMhz / 1000, "ГГц",
                    format: v => v.HasValue ? $"≈ {v:0.00} ГГц" : "–");
                Field("temperature", "Макс. температура (Core Temp)", p => p.Cpu.CoreTempMaxC, "°C", limit: p => p.Cpu.CoreTempLimitC);
                Field("utility", "ProcUtil", p => p.Cpu.ProcessorUtilityPct, "%", false);
                Field("processes", "Процессы", p => p.ProcessCount, "");
                Field("threads", "Потоки", p => p.Cpu.Threads, "");
                Field("handles", "Дескрипторы", p => p.Cpu.Handles, "");
                Field("logical", "Логические ЦП", p => p.Cpu.LogicalProcessors, "", plot: false);
                Field("cores", "Ядра", p => p.Cpu.Topology?.Cores, "", false, false);
                Field("sockets", "Сокеты", p => p.Cpu.Topology?.Sockets, "", false, false);
                Field("l1", "Кеш L1", p => p.Cpu.Topology?.L1Bytes / 1024d, "КБ", false, false);
                Field("l2", "Кеш L2", p => p.Cpu.Topology?.L2Bytes / 1048576d, "МБ", false, false);
                Field("l3", "Кеш L3", p => p.Cpu.Topology?.L3Bytes / 1048576d, "МБ", false, false);
                Cards.Add(new("uptime", "Время работы", p => p.Cpu.Uptime is TimeSpan t ? $"{t.Days} д {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}" : null));
                break;
            case ResourceKind.Memory:
                Field("load", "Использовано", metric.Read, "%", true, false);
                Field("used", "Занято", p => p.Memory.UsedGb, "ГБ", limit: p => p.Memory.TotalGb);
                Field("free", "Доступно", p => p.Memory.FreeGb, "ГБ", limit: p => p.Memory.TotalGb);
                Field("commit", "Выделено", p => p.Memory.CommitUsedGb, "ГБ", limit: p => p.Memory.CommitTotalGb);
                Field("limit", "Лимит", p => p.Memory.CommitTotalGb, "ГБ", false, false);
                Field("total", "Всего", p => p.Memory.TotalGb, "ГБ", false, false);
                static double? PhysicalMb(HistoryPoint p) => p.Memory.TotalGb * 1024;
                Field("cache", "Кеш системы", p => p.Memory.CacheMb, "МБ", limit: PhysicalMb);
                Field("paged", "Выгружаемый пул", p => p.Memory.PagedPoolMb, "МБ");
                Field("nonpaged", "Невыгружаемый пул", p => p.Memory.NonpagedPoolMb, "МБ", limit: PhysicalMb);
                Field("modified", "Изменено", p => p.Memory.ModifiedPageListMb, "МБ", false, limit: PhysicalMb);
                Field("writes", "Запись страниц", p => p.Memory.PageWritesPerSec, "оп/с", false);
                break;
            case ResourceKind.Graphics:
                GraphicsActivity? Gpu(HistoryPoint p) => p.Devices.Graphics.FirstOrDefault(g => g.Id == metric.Key);
                Field("busy", "Загрузка", metric.Read, "%", true, false);
                Field("temperature", "Температура", p => Gpu(p)?.TemperatureC, "°C", limit: p => Gpu(p)?.Limits?.TemperatureC);
                Field("dedicated", "Выделенная память", p => Gpu(p)?.DedicatedMb, "МБ", limit: p => Gpu(p)?.Limits?.DedicatedMb);
                Field("shared", "Общая память", p => Gpu(p)?.SharedMb, "МБ", limit: p => Gpu(p)?.Limits?.SharedMb);
                Field("vramClock", "Частота видеопамяти", p => Gpu(p)?.MemoryMhz, "МГц", false);
                Field("fan", "Вентилятор", p => Gpu(p)?.FanRpm, "об/мин", false,
                    format: v => v == null ? Metric.Number(null) : $"{v:0} об/мин", limit: p => Gpu(p)?.Limits?.FanRpm);
                Field("power", "Мощность", p => Gpu(p)?.PowerPct, "%", false);
                Field("combined", "Всего занято", p => Gpu(p)?.DedicatedMb + Gpu(p)?.SharedMb, "МБ", false,
                    limit: p => Gpu(p)?.Limits is { } limits ? limits.DedicatedMb + limits.SharedMb : null);
                foreach (var engine in new[] { "3D", "Copy", "VideoEncode", "VideoDecode" })
                {
                    var title = engine switch { "Copy" => "Копирование", "VideoDecode" => "Декодирование", "VideoEncode" => "Кодирование", _ => engine };
                    Field("engine" + engine, title, p => Gpu(p)?.Engines?.TryGetValue(engine, out double busy) == true ? busy : null, "%", false);
                }
                Cards.Add(new("model", "Модель", p => Gpu(p)?.Name, false));
                break;
            case ResourceKind.Disk:
                var diskName = metric.Key[4..];
                PhysicalDiskSummary? Disk(HistoryPoint p) => p.PhysicalDisks.FirstOrDefault(d => d.Name == diskName);
                Field("active", "Активность", metric.Read, "%", true, false);
                Field("read", "Чтение", p => Disk(p)?.ReadMbPerSec, "", format: Rate);
                Field("write", "Запись", p => Disk(p)?.WriteMbPerSec, "", format: Rate);
                Field("transfer", "Суммарно", p => Disk(p)?.ReadMbPerSec + Disk(p)?.WriteMbPerSec, "", false, format: Rate);
                Field("temperature", "Температура", p => Disk(p)?.TemperatureC, "°C", limit: p => Disk(p)?.TemperatureLimitC);
                Field("response", "Время отклика", p => Disk(p)?.ResponseMs, "мс");
                Field("queue", "Очередь", p => Disk(p)?.QueueLength, "");
                Field("capacity", "Ёмкость", p => Disk(p)?.CapacityBytes / 1073741824d, "ГБ", false, false);
                Cards.Add(new("medium", "Носитель", p => Disk(p)?.MediaType));
                Cards.Add(new("bus", "Интерфейс", p => Disk(p)?.BusType));
                break;
            case ResourceKind.Network:
                Field("receive", "Приём", metric.Read, "", format: Metric.Speed);
                Field("send", "Отправка", metric.Send!, "", format: Metric.Speed);
                Field("sum", "Суммарно", p => metric.Read(p) + metric.Send!(p), "", false, format: Metric.Speed);
                if (metric.IsExternalNetwork) break;
                var name = metric.AdapterName;
                NetworkActivity? Net(HistoryPoint p) => p.Devices.Network.FirstOrDefault(n => n.Name == name);
                Field("link", "Скорость линии", p => Net(p)?.LinkBps, "", plot: false, format: Metric.Speed);
                Cards.Add(new("type", "Подключение", p => Net(p)?.ConnectionType));
                Cards.Add(new("ipv4", "IPv4", p => Net(p)?.LocalAddress));
                Cards.Add(new("adapter", "Адаптер", p => Net(p)?.Name, false));
                break;
        }
    }
}
