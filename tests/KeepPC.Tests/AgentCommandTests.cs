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
            File.Copy(Path.Combine(AppContext.BaseDirectory, "KeepPC.Desktop.dll"), desktop);
            var agent = new AgentCommand(desktop);
            await Assert.That(agent.ForSample("sample")).IsNull();
            await File.WriteAllTextAsync(cli, "other", TestContext.Current!.Execution.CancellationToken);
            await Assert.That(agent.ForSample("sample")).IsNull();
            File.Copy(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"), cli, true);
            string? expected = directory == "other" ? null : $"& '{cli.Replace("'", "''")}' history --sample sample --json";
            await Assert.That(agent.ForSample("sample")).IsEqualTo(expected);
            var clipboard = new ShellTests.ClipboardDouble();
            var dashboard = new Wpf.ViewModels.DashboardViewModel(clipboard, agent);
            var id = Guid.NewGuid();
            dashboard.Display(ShellTests.Report(id, 1, 2));
            dashboard.Seek(0);
            dashboard.Display(ShellTests.Report(id, 1, 2, 3));
            dashboard.CopyCommand.Execute(null);
            await Assert.That(clipboard.Text).IsEqualTo(expected?.Replace("--sample sample ", $"--sample {id:N}/1 ", StringComparison.Ordinal));
            clipboard.Text = null;
            dashboard.Display(ShellTests.Report(id, 2, 3));
            dashboard.CopyCommand.Execute(null);
            await Assert.That(clipboard.Text).IsNull();
        }
        finally { root.Delete(true); }
    }
}
