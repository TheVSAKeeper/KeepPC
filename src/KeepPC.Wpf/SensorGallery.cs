using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal static class SensorGallery
{
    internal static void Display(MonitorShellViewModel shell, HistoryReport report, string name)
    {
        shell.Sensors.Mode = name == "sensors-all" ? 1 : 0;
        shell.Sensors.Search = name == "sensors-empty" ? "XYZ" : "";
        shell.Dashboard.Display(report with
        {
            Samples = report.Samples.Select((point, index) => point with
            {
                Devices = point.Devices with
                {
                    Sensors = new(point.CapturedAtUtc, [
                        new("cpu", "CPU · Процессор", false, [
                            new("cpu/t", "Package", "°C", 51 + 4 * Math.Sin(index / 6d) + index % 4, 90),
                            new("cpu/t1", "CCD1 (Tdie)", "°C", 48.5),
                            new("cpu/t2", "CCD2 (Tdie)", "°C", 40.1),
                            new("cpu/p", "Мощность", "Вт", 54.6),
                            new("cpu/v", "Vcore", "В", 1.032),
                            new("cpu/c", "Частота", "МГц", 4350)]),
                        new("gpu", "GPU · Видеокарта с длинным названием модели", false, [
                            new("gpu/t", "GPU Core", "°C", 40),
                            new("gpu/h", "GPU Hot Spot", "°C", 57.4),
                            new("gpu/m", "GPU Memory Junction", "°C", null),
                            new("gpu/f", "Вентилятор", "об/мин", 0)]),
                        new("disk", "SSD · Накопитель", true, [new("disk/t", "Температура", "°C", 72, 70)])], true, false)
                }
            }).ToArray()
        });
    }
}
