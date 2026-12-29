using System.Reflection;
using System.Runtime.InteropServices;
using KeepPC.Windows;
using static KeepPC.Benchmarks.Probes.ProbeProcess;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class WindowsLayoutProbe
{
    internal static Task RunAsync(ProbeRun run)
    {
        if (WindowsToolchain.Find(run, graphicsHeaders: true) is not { } tools) return Task.CompletedTask;
        using var workspace = new ProbeBuild();
        tools.Build(workspace, workspace.Folder, tools.Compiler, "/nologo", "/std:c++17", "/EHsc", "/W4", "/WX",
            "/external:anglebrackets", "/external:W0", Path.Combine(AppContext.BaseDirectory, "Probes/windows-layout.cpp"), "gdi32.lib");
        string output = Execute(Command(Path.Combine(workspace.Folder, "windows-layout.exe")));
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
}
