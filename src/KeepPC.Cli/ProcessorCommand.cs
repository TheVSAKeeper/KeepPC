using KeepPC.Cli.Formatting;
using KeepPC.Windows;

namespace KeepPC.Cli;

internal static class ProcessorCommand
{
    internal static int Number(string[] args)
    {
        int? number = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "--json" or "-j") continue;
            if (args[i] != "--number" || number.HasValue || ++i >= args.Length ||
                !int.TryParse(args[i], out int value) || value < 0)
                throw new ArgumentException("Укажите номер логического ЦП, например keeppc cpu --number 0.", nameof(args));
            number = value;
        }
        return number ?? throw new ArgumentException("Укажите номер логического ЦП, например keeppc cpu --number 0.", nameof(args));
    }

    internal static async Task<int> RunAsync(string[] args, bool json)
    {
        int number = Number(args);
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            stop.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try
        {
            var measurement = await ProcessorTrace.MeasureAsync(0, number, stop.Token).ConfigureAwait(false);
            if (json) Console.WriteLine(ConsoleFormatter.ToJson(measurement));
            else if (measurement.Unavailable != null) await Console.Error.WriteLineAsync(measurement.Unavailable).ConfigureAwait(false);
            else
            {
                Console.WriteLine($"ЦП {number} · {measurement.StartedAtUtc:O} · 1 с");
                foreach (var row in measurement.Rows)
                    Console.WriteLine($"  {row.Name} ({row.Pid}) {row.Milliseconds:F1} мс");
            }
            return measurement.Unavailable == null ? 0 : 1;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
        finally { Console.CancelKeyPress -= Cancel; }
    }
}
