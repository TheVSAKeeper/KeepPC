using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KeepShell.Services.Platform;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeProcess
{
    internal static string Dotnet => Path.GetFullPath("../../../dotnet.exe", RuntimeEnvironment.GetRuntimeDirectory());

    internal static async Task<int> RunIsolatedAsync(string file, string directory, params string[] arguments)
    {
        using var errors = Console.OpenStandardError();
        var result = await SmokeProcess.RunAsync(new SmokeStartInfo(file, arguments)
        {
            WorkingDirectory = directory,
            StandardError = errors
        });
        if (result.Succeeded) return 0;
        if (result.FailureStage == SmokeFailureStage.Exit && result.ExitCode is { } code) return code;
        throw new InvalidOperationException($"Не удалось выполнить пробу на отдельном рабочем столе ({result.FailureStage}).",
            result.Error);
    }

    internal static ProcessStartInfo Command(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    internal static string Execute(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не запущен процесс пробы.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode == 0) return output;
        Console.Error.WriteLine(output);
        throw new InvalidOperationException($"Не выполнено действие {Path.GetFileName(start.FileName)}.");
    }
}
