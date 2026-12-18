using KeepPC.Wpf;

namespace KeepPC.Tests;

public sealed class AgentCommandTests
{
    [Test]
    [Arguments(".")]
    [Arguments("desktop")]
    [Arguments("other")]
    public async Task OnlyCopiesProductFromInstallation(string directory)
    {
        var root = Directory.CreateTempSubdirectory("keeppc-agent-");
        try
        {
            var cli = Path.Combine(root.FullName, "keeppc.exe");
            var desktop = Path.Combine(root.CreateSubdirectory(directory).FullName, "KeepPC.Desktop.exe");
            var agent = new AgentCommand(desktop);
            await Assert.That(agent.ForSample("sample")).IsNull();
            await File.WriteAllTextAsync(cli, "other", TestContext.Current!.Execution.CancellationToken);
            await Assert.That(agent.ForSample("sample")).IsNull();
            File.Copy(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"), cli, true);
            string? expected = directory == "other" ? null : $"& '{cli.Replace("'", "''")}' history --sample sample --json";
            await Assert.That(agent.ForSample("sample")).IsEqualTo(expected);
        }
        finally { root.Delete(true); }
    }
}
