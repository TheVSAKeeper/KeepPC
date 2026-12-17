using System.IO;

namespace KeepPC.Wpf;

public sealed class AgentCommand
{
    public string ForSample(string key)
    {
        var directory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var path = Path.Combine(directory, "keeppc.exe");
        if (!File.Exists(path)) path = Path.GetFullPath(Path.Combine(directory, "..", "keeppc.exe"));
        var command = File.Exists(path) ? $"& '{path.Replace("'", "''")}'" : "keeppc";
        return $"{command} history --sample {key} --json";
    }
}
