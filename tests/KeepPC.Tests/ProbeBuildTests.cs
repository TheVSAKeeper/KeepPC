using System.Diagnostics;
using KeepPC.Benchmarks.Probes;

namespace KeepPC.Tests;

public sealed class ProbeBuildTests
{
    [Test]
    public async Task InheritedHandleProtectsAbandonedBuildButAllowsOwnerCleanup()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var build = new ProbeBuild(root.FullName);
            using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sort.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true
            })!;
            try
            {
                build.Dispose();
                await Assert.That(child.HasExited).IsFalse();
                await Assert.That(root.EnumerateFileSystemInfos().Any()).IsFalse();
            }
            finally
            {
                child.StandardInput.Close();
                await child.WaitForExitAsync();
            }
        }
        finally { root.Delete(true); }
    }

    [Test]
    public async Task ParallelBuildsKeepTheirOwnFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using (var first = new ProbeBuild(root.FullName))
            {
                string output = Path.Combine(first.Folder, "probe.obj");
                await File.WriteAllTextAsync(output, "object");
                using var second = new ProbeBuild(root.FullName);
                await Assert.That(second.Folder).IsNotEqualTo(first.Folder);
                await Assert.That(File.Exists(output)).IsTrue();
            }
            await Assert.That(root.EnumerateFileSystemInfos().Any()).IsFalse();
        }
        finally { root.Delete(true); }
    }

    [Test]
    [Arguments("owned", false)]
    [Arguments("foreign", true)]
    [Arguments("unmarked", true)]
    [Arguments("locked", true)]
    public async Task OnlyAbandonedBuildsAreCollected(string state, bool keep)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string id = Guid.NewGuid().ToString("N");
            var entry = root.CreateSubdirectory(id);
            string folder = entry.CreateSubdirectory("build").FullName;
            string marker = Path.Combine(entry.FullName, ".owner");
            string file = Path.Combine(folder, "probe.exe");
            await File.WriteAllTextAsync(file, "binary");
            if (state != "unmarked")
                await File.WriteAllTextAsync(marker, "KeepPC.ProbeBuild/" + (state == "foreign" ? Guid.NewGuid().ToString("N") : id));
            using var busy = state == "locked" ? File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            using var current = new ProbeBuild(root.FullName);
            await Assert.That(File.Exists(file)).IsEqualTo(keep);
            await Assert.That(File.Exists(marker)).IsEqualTo(keep && state != "unmarked");
        }
        finally { root.Delete(true); }
    }
}
