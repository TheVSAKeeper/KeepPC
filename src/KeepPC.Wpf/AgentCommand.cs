using System.IO;
using KeepPC.Updates;

namespace KeepPC.Wpf;

public sealed class AgentCommand
{
    private readonly string? _desktop;
    public AgentCommand() : this(Environment.ProcessPath) { }
    internal AgentCommand(string? desktop) => _desktop = desktop;

    public string? ForSample(string key)
    {
        if (_desktop == null) return null;
        try
        {
            var path = ProductInstallation.FromDesktop(_desktop).Cli;
            return path == null ? null : $"& '{path.Replace("'", "''")}' history --sample {key} --json";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
