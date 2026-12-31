using System.Text.Json;
using KeepShell.Services.Platform;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeCatalog
{
    private sealed record Scenario(string Name, string Description, Func<ProbeRun, Task> Check, bool Window = false);

    private static Scenario Window(string name, string description, Func<WindowHost, Task> check) =>
        new(name, description, run => WindowHost.RunAsync(run, check), Window: true);

    private static readonly Scenario[] Cases =
    [
        new("usage", "Час одинаковых замеров с учётом времени приложений и без него", UsageProbe.RunAsync),
        new("history", "Десять часов, утренний пик и повторное использование PID", HistoryProbe.RunAsync),
        new("storage", "Объём часовой истории при разной частоте изменения показаний", StorageProbe.RunAsync),
        new("rolling", "Сутки с часовым окном и сменой процессов", RollingProbe.RunAsync),
        new("pipe", "Запросы окна и потоковый экспорт CLI через отдельный канал", PipeProbe.RunAsync),
        new("windows", "Этапы сбора Windows и точность истории реальных процессов", WindowsProbe.RunAsync),
        new("pdh", "Совпадение показаний Windows при повторном использовании памяти", PdhProbe.RunAsync),
        new("core", "Учёт времени на логическом процессоре и отмена замера", CoreProbe.RunAsync),
        new("sdk", "Сверка объявлений x64 и пределов графики с Windows SDK", WindowsLayoutProbe.RunAsync),
        new("native", "Запуск CLI через .NET и NativeAOT с проверкой вывода", NativeProbe.RunAsync),
        new("loopback", "Учёт TCP и UDP через локального посредника по IPv4 и IPv6", LoopbackProbe.RunAsync),
        new("gallery", "Интерфейс в двух темах и двух размерах окна", GalleryProbe.RunAsync),
        new("startup", "Пять запусков окна до снимка одной и той же страницы", GalleryProbe.StartupAsync),
        Window("replay", "Обновление монитора с десятью часами показаний", ReplayProbe.RunAsync),
        Window("table", "Обновление таблицы, прокрутка и выбор процесса", TableProbe.RunAsync),
        Window("desktop", "Окно со своим сборщиком во всех режимах", LiveWindowProbe.OwnerAsync),
        Window("memory", "Память отдельного или выбранного окна KeepPC", LiveWindowProbe.MemoryAsync),
        Window("reader", "Второе окно и работа отдельного сборщика после его закрытия", LiveWindowProbe.ReaderAsync),
        Window("launch", "История завершённого процесса и переходы с графика", LaunchProbe.RunAsync)
    ];

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--probe", "list"])
        {
            Console.WriteLine(JsonSerializer.Serialize(Cases.Select(c => new { c.Name, c.Description })));
            return 0;
        }

        var original = args;
        bool narrow = args is ["--probe", "table", _, _, .., "--narrow"];
        if (narrow) args = args[..^1];
        int? monitor = null;
        if (args is ["--probe", "table", _, _, .., "--monitor", var display])
        {
            if (!int.TryParse(display, out int number) || number <= 0)
            {
                Console.Error.WriteLine("Укажите номер подключённого монитора.");
                return 2;
            }
            monitor = number;
            args = args[..^2];
        }

        int processId = 0;
        if (args is [.. var prefix, "--process-id", var target])
        {
            if (prefix is not ["--probe", "memory", _, _, ..] || prefix.Contains("--trace") ||
                !int.TryParse(target, out processId) || processId <= 0)
            {
                Console.Error.WriteLine("Укажите PID окна KeepPC только для memory без профиля пробы.");
                return 2;
            }
            args = prefix;
        }

        if (args is not ["--probe", var name, var directory, var duration, .. var extra] ||
            extra is not ([] or ["--trace"] or ["--timeline"] or ["--trace", "--timeline"]) ||
            Cases.FirstOrDefault(c => c.Name == name) is not { } scenario ||
            !int.TryParse(duration, out int seconds) || seconds <= 0)
        {
            Console.Error.WriteLine("Запустите tools/run-probes.ps1 -List, чтобы выбрать проверку.");
            return 2;
        }

        var run = new ProbeRun(directory, seconds, extra.Contains("--trace"), name == "memory" || extra.Contains("--timeline"))
        {
            Monitor = monitor,
            Narrow = narrow
        };
        try
        {
            if (processId != 0)
            {
                run.RunningWindow = true;
                await DesktopMemoryProbe.RunAsync(run, processId);
                run.Save(name, null);
                return 0;
            }
            // Child profiles and extraction directories belong to this invocation.
            string scratch = Directory.CreateDirectory(run.FileName("scratch")).FullName;
            Environment.SetEnvironmentVariable("TEMP", scratch);
            Environment.SetEnvironmentVariable("TMP", scratch);
            Environment.SetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR", scratch);
            if (scenario.Window && !monitor.HasValue && !SmokeProcess.IsIsolated)
                return await ProbeProcess.RunIsolatedAsync(Path.Combine(AppContext.BaseDirectory, "KeepPC.Benchmarks.exe"),
                    directory, original);
            Task Check(ProbeRun current) => current.Timeline
                ? ProbeTimeline.RecordAsync(current, scenario.Check) : scenario.Check(current);
            if (run.Trace) await ProbeTrace.RecordAsync(run, Check);
            else await Check(run);
            run.Save(name, null);
            return 0;
        }
        catch (Exception ex)
        {
            run.Save(name, ex);
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
