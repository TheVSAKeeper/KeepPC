using System.IO;
using System.Runtime.InteropServices;

namespace KeepPC.Wpf;

internal static class LaunchPurpose
{
    internal static bool Supports(string name) =>
        name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("node", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("python", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("pythonw", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("java", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("javaw", StringComparison.OrdinalIgnoreCase);

    // Copy only tokens needed to recognize the host's own syntax. Never look for files
    // in the application's trailing arguments, an inline command or an unknown option.
    internal static string? Read(string image, string? command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\0') || !Supports(image)) return null;
        nint argv = CommandLineToArgvW(command, out int count);
        if (argv == 0) return null;
        try
        {
            var args = new Arguments(argv, count);
            string executable = Path.GetFileName(args[0]);
            if (executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) executable = executable[..^4];
            if (!image.Equals(executable, StringComparison.OrdinalIgnoreCase)) return null;
            return image.ToLowerInvariant() switch
            {
                "dotnet" => Dotnet(args),
                "node" => Node(args),
                "python" or "pythonw" => Python(args),
                "pwsh" or "powershell" => PowerShell(args),
                "java" or "javaw" when args[1] == "-jar" => Script(args[2], ".jar"),
                _ => null
            };
        }
        finally { LocalFree(argv); }
    }

    private readonly ref struct Arguments(nint argv, int count)
    {
        internal string this[int index] => index < count
            ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * IntPtr.Size)) ?? "" : "";
    }

    private static string? Dotnet(Arguments args)
    {
        string verb = args[1];
        if (verb == "exec")
        {
            int target = 2;
            while (args[target] is "--depsfile" or "--runtimeconfig" or "--additionalprobingpath"
                or "--fx-version" or "--roll-forward" or "--additional-deps") target += 2;
            return Script(args[target], ".dll");
        }

        string? action = verb switch
        {
            "build" or "msbuild" => "Сборка",
            "run" => "Запуск",
            "watch" => "Наблюдение",
            "test" or "vstest" => "Тесты",
            "publish" => "Публикация",
            "restore" => "Восстановление пакетов",
            "clean" => "Очистка",
            "pack" => "Упаковка",
            _ => null
        };
        if (action == null) return Script(verb, ".dll", ".cs");
        for (int i = 2; ; i++)
        {
            string token = args[i];
            if (token is "" or "--") return action;
            if (token is "--project" or "--solution" || token == "-p" && verb == "run")
                return Project(args[i + 1], action);
            if (token.StartsWith("--project=", StringComparison.Ordinal)) return Project(token[10..], action);
            if (token.StartsWith("--solution=", StringComparison.Ordinal)) return Project(token[11..], action);
            if (token is "-c" or "--configuration" or "-f" or "--framework" or "-r" or "--runtime"
                or "-v" or "--verbosity" or "--launch-profile" or "--arch" or "--os" or "-o" or "--output")
            {
                i++;
                continue;
            }
            if (token is "--no-build" or "--no-restore" or "--no-dependencies" or "--no-launch-profile" or "--nologo") continue;
            if (verb == "watch" && token is "run" or "test" or "build")
            {
                action = token == "run" ? "Автозапуск" : token == "test" ? "Автотесты" : "Автосборка";
                continue;
            }
            if (verb == "run") return token == "--file" ? Script(args[i + 1], ".cs") ?? action : action;
            if (verb == "vstest" && FileName(token) is { } assembly && Path.GetExtension(assembly).ToLowerInvariant() is ".dll" or ".exe")
                return $"{assembly} · {action}";
            return Project(token, action);
        }
    }

    private static string Project(string token, string action)
    {
        var file = FileName(token);
        if (file == null) return action;
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension is not (".csproj" or ".fsproj" or ".vbproj" or ".sln" or ".slnx" or ".slnf")) return action;
        var name = Path.GetFileNameWithoutExtension(file);
        return name.Length > 0 ? $"{name} · {action}" : action;
    }

    private static string? Python(Arguments args)
    {
        int i = 1;
        while (args[i] is "-u" or "-B" or "-I" or "-O" or "-OO" or "-s" or "-S" or "-E") i++;
        if (args[i] != "-m") return Script(args[i], ".py", ".pyw");
        string module = args[i + 1];
        return module.Split('.').All(part => part.Length > 0 && !char.IsDigit(part[0]) &&
            part.All(c => char.IsLetterOrDigit(c) || c == '_')) ? $"{module} · Модуль" : null;
    }

    private static string? Node(Arguments args)
    {
        int i = 1;
        while (args[i] is "--inspect" or "--inspect-brk" or "--enable-source-maps" or "--no-warnings") i++;
        return Script(args[i], ".js", ".cjs", ".mjs", ".ts", ".cts", ".mts");
    }

    private static string? PowerShell(Arguments args)
    {
        int i = 1;
        while (args[i].ToLowerInvariant() is "-noprofile" or "-nop" or "-nologo" or "-noninteractive" or "-noexit"
            or "-sta" or "-mta") i++;
        if (args[i].ToLowerInvariant() is "-file" or "-f") i++;
        return Script(args[i], ".ps1");
    }

    private static string? Script(string token, params ReadOnlySpan<string> extensions)
    {
        string? file = FileName(token);
        return file != null && extensions.Contains(Path.GetExtension(file).ToLowerInvariant())
            ? $"{file} · Запуск" : null;
    }

    private static string? FileName(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token[0] is '-' or '@' || token.Contains("://", StringComparison.Ordinal)
            || token.AsSpan().IndexOfAny('=', '?', '#') >= 0) return null;
        string file = Path.GetFileName(token);
        if (file.Length == 0 || file[0] is '.' or '-' || !file.All(c => char.IsLetterOrDigit(c) ||
            c is ' ' or '.' or '-' or '_' or '(' or ')' or '+')) return null;
        return file;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
