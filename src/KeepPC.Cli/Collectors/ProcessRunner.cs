using System.Diagnostics;
using System.Text;

namespace KeepPC.Cli.Collectors;

internal static class ProcessRunner
{
    internal sealed record RunResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    internal static RunResult Run(string fileName, IEnumerable<string> arguments, int timeoutMs = 5000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                return new RunResult(-1, string.Empty, "Failed to start process", false);
            }

            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process finished between the wait and termination request.
                }
                catch (Exception ex) when (!process.HasExited)
                {
                    return new RunResult(-1, string.Empty, $"Timed out, termination unconfirmed for PID {process.Id}: {ex.Message}", true);
                }

                process.WaitForExit();
                Task.WhenAll(outTask, errTask).GetAwaiter().GetResult();
                return new RunResult(-1, string.Empty, "Timed out", true);
            }

            return new RunResult(process.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult(), false);
        }
        catch (Exception ex)
        {
            return new RunResult(-1, string.Empty, ex.Message, false);
        }
    }
}
