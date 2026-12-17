using System.Windows.Media;
using KeepPC.Monitor;

namespace KeepPC.Wpf;

internal sealed record Metric(string Key, string Title, Brush Color, Func<HistoryPoint, double?> Read,
    Func<HistoryPoint, string> Detail, Func<HistoryPoint, string> Describe, int Sort = 0,
    Func<HistoryPoint, double?>? Send = null)
{
    internal static string Number(double? value) => value?.ToString("0.#") ?? "—";
    internal static string Speed(double? bps) => bps switch
    {
        null => "—",
        >= 1e9 => $"{bps / 1e9:0.#} Гбит/с",
        >= 1e6 => $"{bps / 1e6:0.#} Мбит/с",
        >= 1e3 => $"{bps / 1e3:0.#} кбит/с",
        _ => $"{bps:0} бит/с"
    };

    internal string Value(HistoryPoint p) => Send != null ? Speed(Read(p)) :
        Read(p) is double value ? $"{value:0.#} %" : "—";

    internal static IEnumerable<Metric> Available(HistoryPoint latest)
    {
        yield return new("cpu", "Процессор", Brushes.LightSkyBlue, p => p.Cpu.ProcessorTimePct,
            p => $"Частота   {Number(p.Cpu.FrequencyMhz)} МГц      ProcUtil   {Number(p.Cpu.ProcessorUtilityPct)} %",
            p => $"{p.Cpu.LogicalProcessors} логических процессоров   ·   {p.ProcessCount} процессов");
        yield return new("ram", "Память", Brushes.Plum, p => p.Memory.TotalGb > 0 ? 100 * p.Memory.UsedGb / p.Memory.TotalGb : null,
            p => $"Доступно   {p.Memory.FreeGb:0.#} ГБ      Выделено   {p.Memory.CommitUsedGb:0.#} из {p.Memory.CommitTotalGb:0.#} ГБ",
            p => $"Занято {p.Memory.UsedGb:0.#} из {p.Memory.TotalGb:0.#} ГБ", 1);

        int index = 0;
        foreach (var adapter in latest.Devices.Graphics)
        {
            var id = adapter.Id;
            yield return new(id, $"Графика {index++}", Brushes.MediumTurquoise,
                p => p.Devices.Graphics.FirstOrDefault(g => g.Id == id)?.BusyPct,
                p => $"Выделенная видеопамять   {Number(p.Devices.Graphics.FirstOrDefault(g => g.Id == id)?.DedicatedMb)} МБ",
                _ => "Загрузка самого занятого блока GPU");
        }

        foreach (var disk in latest.PhysicalDisks)
        {
            var name = disk.Name;
            yield return new("disk" + name, "Диск " + name, Brushes.YellowGreen,
                p => p.PhysicalDisks.FirstOrDefault(d => d.Name == name)?.ActivePct,
                p =>
                {
                    var d = p.PhysicalDisks.FirstOrDefault(d => d.Name == name);
                    return $"Чтение   {Number(d?.ReadMbPerSec)} МБ/с     Запись   {Number(d?.WriteMbPerSec)} МБ/с";
                }, p => $"Активное время   ·   Очередь {Number(p.PhysicalDisks.FirstOrDefault(d => d.Name == name)?.QueueLength)}", 2);
        }

        foreach (var net in latest.Devices.Network)
        {
            string name = net.Name;
            string title = name.Contains("Ethernet") ? "Ethernet" : name.Contains("Wi-Fi") ? "Wi-Fi" : name;
            yield return new("net" + name, title, Brushes.LightSalmon,
                p => p.Devices.Network.FirstOrDefault(n => n.Name == name)?.ReceiveBps,
                p => $"Приём   {Speed(p.Devices.Network.FirstOrDefault(n => n.Name == name)?.ReceiveBps)}     Отправка   {Speed(p.Devices.Network.FirstOrDefault(n => n.Name == name)?.SendBps)}",
                _ => name, 0, p => p.Devices.Network.FirstOrDefault(n => n.Name == name)?.SendBps);
        }
    }
}
