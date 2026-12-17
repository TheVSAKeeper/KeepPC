using System.IO;

namespace KeepPC.Wpf;

public sealed class AgentCommand
{
    public string ForSample(string key)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "keeppc.exe");
        if (!File.Exists(path)) path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "keeppc.exe"));
        var command = File.Exists(path) ? $"& '{path.Replace("'", "''")}'" : "keeppc";
        return $"{command} history --sample {key} --json";
    }
}
