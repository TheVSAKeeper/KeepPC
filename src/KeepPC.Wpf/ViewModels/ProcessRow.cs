using System.Windows.Media;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed record ProcessRow(string Name, string? Pid, double? Cpu, double? Memory, double? Io,
    string? Group = null, bool Expanded = false, bool Child = false)
{
    public IReadOnlyList<string> Windows { get; init; } = [];
    public DateTimeOffset? StartedAtUtc { get; init; }
    public ProcessInstance? Instance { get; init; }
    public bool Pinned { get; init; }
    public bool Compared { get; init; }
    public bool CanClose { get; init; }
    public double CpuBar { get; init; }
    public double MemoryBar { get; init; }
    public double IoBar { get; init; }
    public string? ExpandLabel => Group == null ? null : $"{(Expanded ? "Свернуть" : "Развернуть")} {(Pid == null ? "группу" : "окна")} {Name}";
    public bool Relay { get; init; }
    public bool Unattributed { get; init; }
    public bool Heading => Memory == null && !Unattributed;
    public string AccessibleName => Relay ? $"{Name}, посредник" : Name;
    public string Hint => Relay ? $"{Name} пересылает данные других приложений. Его скорость показана отдельно и не входит в расчёт долей." :
        Unattributed ? "Измеренный трафик, для которого не удалось определить процесс." : Name;
    public string? CpuText => Heading ? null : Cpu is null ? Metric.Number(null) : $"{Cpu:0.0} %";
    public ImageSource? Icon { get; init; }
    public IReadOnlyList<ProcessCell> Cells { get; init; } = [];
    public IReadOnlyList<ProcessLiveEntry> Members { get; init; } = [];
}
