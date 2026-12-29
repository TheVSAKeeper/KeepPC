using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using static KeepPC.Benchmarks.Probes.ProbeProcess;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class NativeProbe
{
    internal static Task RunAsync(ProbeRun run)
    {
        if (WindowsToolchain.Find(run) is not { } tools) return Task.CompletedTask;
        string root = Environment.CurrentDirectory;
        using var workspace = new ProbeBuild();
        string build = Path.GetRelativePath(root, workspace.Folder);
        tools.Build(workspace, root, Dotnet, "msbuild", "tools/quality.proj", "-nologo", "-t:BuildNative", "-p:Native=" + build);

        string managed = Path.Combine(AppContext.BaseDirectory, "keeppc.exe");
        string native = Path.Combine(build, "publish", "keeppc.exe");
        const int rounds = 20;
        var framework = new double[rounds];
        var compiled = new double[rounds];
        string? reference = null;
        for (int i = 0; i < rounds; i++)
        {
            // Alternate the order so that neither build always gets a warm start.
            if (i % 2 == 0) framework[i] = TimeHelp(managed);
            compiled[i] = TimeHelp(native);
            if (i % 2 != 0) framework[i] = TimeHelp(managed);
        }
        run.Timings("managed", framework);
        run.Timings("native", compiled);
        run.Record("output", new
        {
            NativeBytes = new FileInfo(native).Length,
            HelpSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reference!)))
        });
        return Task.CompletedTask;

        double TimeHelp(string path)
        {
            var command = Command(path, "--help");
            long start = Stopwatch.GetTimestamp();
            string output = Execute(command);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Require(output.Length > 0 && (reference ??= output) == output, "Текст справки CLI различается.");
            return elapsed;
        }
    }
}
