using System.Windows.Media;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed record ProcessRow(string Name, string? Pid, double? Cpu, double? Memory, double? Io,
    string? Group = null, bool Expanded = false, bool Child = false)
{
    public ProcessLiveEntry? Entry { get; init; }
    public IReadOnlyList<string> Windows { get; init; } = [];
    public DateTimeOffset? StartedAtUtc { get; init; }
    public ProcessInstance? Instance { get; init; }
    public bool Pinned { get; init; }
    public bool Compared { get; init; }
    public bool CanClose { get; init; }
    public double CpuBar { get; init; }
    public double MemoryBar { get; init; }
    public double IoBar { get; init; }
    public string? ExpandLabel => Group == null ? null : $"{(Expanded ? "Свернуть" : "Развернуть")} {(Entry == null ? "группу" : "окна")} {Name}";
    public bool Heading => Memory == null;
    public string? CpuText => Heading ? null : Cpu is null ? Metric.Number(null) : $"{Cpu:0.#} %";
    public ImageSource? Icon { get; init; }
    public IReadOnlyList<ProcessCell> Cells { get; init; } = [];
    public IReadOnlyList<ProcessLiveEntry> Members { get; init; } = [];
}
