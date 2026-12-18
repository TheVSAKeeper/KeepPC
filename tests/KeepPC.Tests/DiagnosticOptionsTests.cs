using KeepPC.Cli;
using KeepPC.Cli.Collectors;

namespace KeepPC.Tests;

public sealed class DiagnosticOptionsTests
{
    [Test]
    [Arguments("snapshot --seconds invalid")]
    [Arguments("disk --seconds")]
    [Arguments("procs --seconds 31")]
    [Arguments("space --top 0")]
    [Arguments("errors --days 91")]
    [Arguments("eventlog --minutes 1441")]
    [Arguments("snapshot --save --json")]
    [Arguments("space --top 4 --top 8")]
    [Arguments("startup --seconds 2")]
    public async Task InvalidOptionDoesNotUseDefault(string line)
    {
        var args = line.Split(' ');
        await Assert.That(() => DiagnosticOptions.Parse(args[0], args)).Throws<FormatException>();
    }

    [Test]
    public async Task SpaceHonorsFullRequestedCount()
    {
        var root = Directory.CreateTempSubdirectory("keeppc-space-");
        try
        {
            for (int i = 0; i < 55; i++) root.CreateSubdirectory($"dir-{i}");
            var options = DiagnosticOptions.Parse("space", ["space", root.FullName, "--top", "55"]);
            await Assert.That(StorageCollector.CollectSpace(options.Paths.Single(), options.Top).Directories.Count).IsEqualTo(55);
        }
        finally { root.Delete(true); }
    }
}
