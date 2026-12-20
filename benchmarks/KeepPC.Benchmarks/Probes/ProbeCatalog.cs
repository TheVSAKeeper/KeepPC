using System.Text.Json;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeCatalog
{
    private sealed record Scenario(string Name, string Description, Func<ProbeRun, Task> Check);

    private static readonly Scenario[] Cases =
    [
        new("history", "Десять часов, утренний пик и повторное использование PID", HistoryProbe.RunAsync)
    ];

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--probe", "list"])
        {
            Console.WriteLine(JsonSerializer.Serialize(Cases.Select(c => new { c.Name, c.Description })));
            return 0;
        }

        if (args is not ["--probe", var name, var directory, var duration] ||
            Cases.FirstOrDefault(c => c.Name == name) is not { } scenario ||
            !int.TryParse(duration, out int seconds) || seconds <= 0)
        {
            Console.Error.WriteLine("Запустите tools/run-probes.ps1 -List, чтобы выбрать проверку.");
            return 2;
        }

        var run = new ProbeRun(directory, seconds);
        try
        {
            await scenario.Check(run);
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
