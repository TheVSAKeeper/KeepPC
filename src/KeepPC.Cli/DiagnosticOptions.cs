namespace KeepPC.Cli;

internal sealed class DiagnosticOptions
{
    internal int Seconds { get; private set; } = 3;
    internal int Minutes { get; private set; } = 5;
    internal int Days { get; private set; } = 7;
    internal int Top { get; private set; }
    internal string? Save { get; private set; }
    internal string? After { get; private set; }
    internal List<string> Paths { get; } = [];

    internal static void Validate(string flag, int value)
    {
        int maximum = flag switch
        {
            "--seconds" => 30,
            "--minutes" => 1440,
            "--days" => 90,
            "--top" => int.MaxValue,
            _ => throw new FormatException($"Неизвестный параметр {flag}.")
        };
        if (value < 1 || value > maximum)
            throw new FormatException($"Для {flag} укажите целое число от 1 до {maximum}.");
    }

    internal static DiagnosticOptions Parse(string command, string[] args)
    {
        var options = new DiagnosticOptions { Top = command == "errors" ? 10 : 12 };
        var seen = new HashSet<string>();
        int pathCount = command switch { "space" => 1, "diff" => 2, _ => 0 };
        for (int i = 1; i < args.Length; i++)
        {
            var flag = args[i].ToLowerInvariant();
            if (flag is "--json" or "-j") continue;
            if (!flag.StartsWith('-') && options.Paths.Count < pathCount)
            {
                options.Paths.Add(args[i]);
                continue;
            }
            if (!seen.Add(flag)) throw new FormatException($"Параметр {flag} указан дважды.");
            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal) || args[i].Equals("-j", StringComparison.OrdinalIgnoreCase))
                throw new FormatException($"Отсутствует значение {flag}.");
            var value = args[i];
            int Number()
            {
                if (!int.TryParse(value, out int number))
                    throw new FormatException($"Для {flag} требуется положительное целое число.");
                Validate(flag, number);
                return number;
            }
            switch (flag)
            {
                case "--seconds" when command is "snapshot" or "disk" or "procs": options.Seconds = Number(); break;
                case "--minutes" when command == "eventlog": options.Minutes = Number(); break;
                case "--days" when command == "errors": options.Days = Number(); break;
                case "--top" when command is "space" or "errors": options.Top = Number(); break;
                case "--save" when command is "snapshot" or "boot-check": options.Save = value; break;
                case "--after" when command == "boot-check": options.After = value; break;
                default: throw new FormatException($"Команда {command} не поддерживает параметр {flag}.");
            }
        }
        return options;
    }
}
