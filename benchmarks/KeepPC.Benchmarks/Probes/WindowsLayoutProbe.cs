using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using KeepPC.Windows;
using Microsoft.Win32;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class WindowsLayoutProbe
{
    internal static Task RunAsync(ProbeRun run)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !Compile(run))
        {
            run.Unavailable("Для сверки нужны x64, MSVC и Windows SDK с заголовками Direct3D.");
            return Task.CompletedTask;
        }

        string output = Execute(new ProcessStartInfo(run.FileName("windows-layout.exe")));
        int types = 0, offsets = 0, adapters = 0;
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split(' ');
            if (parts[0] == "gpu")
            {
                CheckAdapter(parts);
                adapters++;
                continue;
            }

            // Resolve private interop declarations in the benchmark only. No test-only APIs in the sampler.
            var type = typeof(WindowsSampler).Assembly.GetType("KeepPC.Windows." + parts[0], throwOnError: true)!;
            int native = int.Parse(parts[2]);
            int managed = parts[1] switch
            {
                "header" => (int)typeof(RealtimeTrace).GetField("NameOffset", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetRawConstantValue()!,
                "size" => Marshal.SizeOf(type),
                _ => Marshal.OffsetOf(type, parts[1]).ToInt32()
            };
            Require(managed == native, $"Для {parts[0]}.{parts[1]} в KeepPC задано {managed}, в Windows SDK {native}.");
            if (parts[1] is "size" or "header") types++; else offsets++;
        }
        Require(types > 0 && offsets > 0, "Не получена разметка структур Windows SDK.");
        if (adapters == 0) run.Unavailable("Нет адаптера для сверки с драйвером.");
        run.Record("verified", new { Types = types, Fields = offsets, Adapters = adapters });
        return Task.CompletedTask;
    }

    private static void CheckAdapter(string[] parts)
    {
        using var adapter = new GraphicsAdapter(parts[1]);
        var expected = GraphicsAdapter.Limits(long.Parse(parts[2]), long.Parse(parts[3]), long.Parse(parts[4]),
            int.Parse(parts[5]), int.Parse(parts[6]));
        Require(adapter.Describe(new(parts[1], null, null)).Limits == expected,
            "Пределы адаптера не совпали с прямым запросом к драйверу.");
    }

    private static bool Compile(ProbeRun run)
    {
        string locator = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(locator) || Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Kits\Installed Roots",
            "KitsRoot10", null) is not string kits) return false;
        string vs = Execute(new ProcessStartInfo(locator)
        {
            ArgumentList = { "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                "-property", "installationPath", "-utf8" }
        }).Trim();
        if (vs.Length == 0 || !Directory.Exists(Path.Combine(kits, "Include"))) return false;
        string version = File.ReadAllText(Path.Combine(vs, "VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt")).Trim();
        string vc = Path.Combine(vs, "VC/Tools/MSVC", version);
        var sdk = new DirectoryInfo(Path.Combine(kits, "Include")).EnumerateDirectories()
            .Where(d => Version.TryParse(d.Name, out _) && File.Exists(Path.Combine(d.FullName, "shared/d3dkmthk.h"))
                && File.Exists(Path.Combine(d.FullName, "um/windows.h")) && File.Exists(Path.Combine(d.FullName, "ucrt/stdio.h")))
            .MaxBy(d => Version.Parse(d.Name));
        if (sdk == null) return false;
        string bin = Path.Combine(vc, "bin/Hostx64/x64");
        string lib = Path.Combine(kits, "Lib", sdk.Name);
        var compiler = new ProcessStartInfo(Path.Combine(bin, "cl.exe"))
        {
            WorkingDirectory = run.Folder,
            ArgumentList = { "/nologo", "/std:c++17", "/EHsc", "/W4", "/WX", "/external:anglebrackets", "/external:W0",
                Path.Combine(AppContext.BaseDirectory, "Probes/windows-layout.cpp"), "gdi32.lib" }
        };
        compiler.Environment["PATH"] = bin + ";" + compiler.Environment["PATH"];
        compiler.Environment["LIB"] = $@"{vc}\lib\x64;{lib}\ucrt\x64;{lib}\um\x64";
        compiler.Environment["INCLUDE"] = $@"{vc}\include;{sdk}\ucrt;{sdk}\um;{sdk}\shared";
        run.Record("toolchain", new { Msvc = version, Sdk = sdk.Name });
        Console.WriteLine(Execute(compiler));
        return true;
    }

    private static string Execute(ProcessStartInfo start)
    {
        start.CreateNoWindow = true;
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не запущена проверка SDK.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode == 0) return output;
        Console.Error.WriteLine(output);
        throw new InvalidOperationException($"Не выполнено действие {Path.GetFileName(start.FileName)}.");
    }
}
