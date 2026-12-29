using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal static class SensorGallery
{
    internal static void Display(MonitorShellViewModel shell, HistoryReport report, string name)
    {
        if (shell.Sensors.InDevice) shell.Sensors.BackCommand.Execute(null);
        shell.Sensors.Statistics = name == "sensors-stats";
        shell.Sensors.Mode = name switch { "sensors-all" or "sensors-stats" => 2, "sensors-temperatures" => 1, _ => 0 };
        shell.Sensors.Search = name == "sensors-empty" ? "XYZ" : "";
        shell.Dashboard.Display(report with
        {
            Samples = report.Samples.Select((point, i) =>
            {
                double cpu = 54 + 4 * Math.Sin(i / 5d) + i % 4 + (i % 25 < 5 ? 13 : 0);
                double gpu = 48 + 8 * Math.Sin(i / 9d) + i % 3;
                return point with
                {
                    Devices = point.Devices with
                    {
                        Sensors = new(point.CapturedAtUtc, [
                            new("cpu", "AMD Ryzen 9", false, [
                                new("cpu/t", "Package", "°C", cpu, 90),
                                new("cpu/t1", "CCD1 (Tdie)", "°C", cpu * 0.9 + i % 5),
                                new("cpu/t2", "CCD2 (Tdie)", "°C", cpu * 0.85 - i % 3),
                                new("cpu/p", "Мощность", "Вт", cpu * 1.65),
                                new("cpu/v", "Vcore", "В", 1.032 + Math.Sin(i) / 10),
                                new("cpu/c", "Частота", "МГц", 4350 + 100 * (i % 6))]),
                            new("gpu", "NVIDIA GeForce RTX", false, [
                                new("gpu/t", "GPU Core", "°C", gpu),
                                new("gpu/h", "GPU Hot Spot", "°C", gpu + 11.4),
                                new("gpu/m", "GPU Memory Junction", "°C", null),
                                new("gpu/f", "Вентилятор", "об/мин", 0)]),
                            new("memory/1", "DDR5 · DIMM 1", true, [new("m1", "DIMM #1", "°C", 41 + i / 12, 55)]),
                            new("memory/2", "DDR5 · DIMM 2", true, [new("m2", "DIMM #2", "°C", 39 + Math.Round(2 * Math.Sin(i / 13d)), 55)]),
                            new("board", "Системная плата", false, [new("board/t", "Чипсет", "°C", 42 + Math.Round(3 * Math.Sin(i / 6d)))]),
                            new("nvme/0", "Диск 0 · NVMe", true, [new("d0", "Температура", "°C", 64 + i / 7, 70)]),
                            new("ssd/1", "Диск 1 · SSD", true, [new("d1", "Температура", "°C", 36 + i / 20)]),
                            new("hdd/2", "Диск 2 · Накопитель с длинным названием", true, [new("d2", "Температура", "°C", 32)])
                        ], true, false)
                    }
                };
            }).ToArray()
        });
    }
}
