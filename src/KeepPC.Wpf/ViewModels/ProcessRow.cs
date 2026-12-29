using System.Windows.Media;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed class ProcessRow(string name, string? pid, double? cpu, double? memory, double? io,
    string? group = null, bool expanded = false, bool child = false)
{
    public string Name { get; } = name;
    public string? Pid { get; } = pid;
    public double? Cpu { get; private set; } = cpu;
    public double? Memory { get; private set; } = memory;
    public double? Io { get; private set; } = io;
    public string? Group { get; } = group;
    public bool Expanded { get; } = expanded;
    public bool Child { get; } = child;
    public IReadOnlyList<WindowTarget> Windows { get; init; } = [];
    public DateTimeOffset? StartedAtUtc { get; init; }
    public ProcessInstance? Instance { get; init; }
    public bool Pinned { get; init; }
    public bool Compared { get; init; }
    public bool CanClose { get; init; }
    public double CpuBar { get; private set; }
    public double MemoryBar { get; private set; }
    public double IoBar { get; private set; }
    public string? ExpandLabel => Group == null ? null : $"{(Expanded ? "Свернуть" : "Развернуть")} {(Pid == null ? "группу" : "окна")} {Name}";
    public bool Relay { get; init; }
    public string? Origin { get; init; }
    public string? Purpose { get; init; }
    public bool ShowOrigin => Origin != null;
    public bool Unattributed { get; init; }
    public bool Heading => Memory == null && !Unattributed;
    public string AccessibleName => (Relay ? $"{Name}, посредник" : Name) + (Origin == null ? "" : $", {Origin}");
    public string Hint => Relay ? $"{AccessibleName}\nПересылает данные других приложений. Скорость показана отдельно и не входит в расчёт долей." :
        Unattributed ? "Измеренный трафик, для которого не удалось определить процесс." : AccessibleName;
    public string? CpuText => Heading ? null : Cpu is null ? Metric.Number(null) : $"{Cpu:0.0} %";
    public ImageSource? Icon { get; init; }
    public IReadOnlyList<ProcessCell> Cells { get; private set; } = [];
    internal IReadOnlyList<ProcessLiveEntry> Members { get; set; } = [];

    internal readonly record struct Key(string? Pid, long? Started, string? Group, string? Label);
    internal Key Identity => Pid != null ? new(Pid, StartedAtUtc?.UtcTicks, null, null) :
        new(null, null, Group, Group == null ? Name : null);

    private bool SameRow(ProcessRow previous) =>
        Name == previous.Name && Pid == previous.Pid && StartedAtUtc == previous.StartedAtUtc &&
        Group == previous.Group && Expanded == previous.Expanded && Child == previous.Child &&
        Pinned == previous.Pinned && Compared == previous.Compared && CanClose == previous.CanClose &&
        Relay == previous.Relay && Unattributed == previous.Unattributed && Heading == previous.Heading &&
        Origin == previous.Origin && Purpose == previous.Purpose && Icon == previous.Icon && Windows.SequenceEqual(previous.Windows);

    private bool SameColumns(IReadOnlyList<ProcessColumn> columns)
    {
        if (columns.Count != Cells.Count) return false;
        for (int i = 0; i < columns.Count; i++)
            if (columns[i] != Cells[i].Column) return false;
        return true;
    }

    internal ProcessRow Present(ProcessRow? previous, IReadOnlyList<ProcessColumn> columns, ProcessValues values,
        double maxCpu, double maxMemory, double maxIo)
    {
        if (!Heading && previous != null && !previous.SameColumns(columns)) previous = null;
        var target = previous != null && SameRow(previous) ? previous : this;
        if (Heading) return target;
        target.Cpu = Cpu;
        target.Memory = Memory;
        target.Io = Io;
        target.CpuBar = maxCpu > 0 ? (Cpu ?? 0) / maxCpu : 0;
        target.MemoryBar = maxMemory > 0 ? (Memory ?? 0) / maxMemory : 0;
        target.IoBar = maxIo > 0 ? (Io ?? 0) / maxIo : 0;
        if (previous == null) Cells = columns.Select(c => new ProcessCell(c)).ToArray();
        else if (target == this)
        {
            // Keep the cell bindings at this position. An open menu still targets the previous process.
            Cells = previous.Cells;
            previous.Cells = [];
        }
        for (int i = 0; i < target.Cells.Count; i++)
        {
            var cell = target.Cells[i];
            cell.Text = values.Text(cell.Column, this);
            cell.Bar = cell.Key switch { "Cpu" => target.CpuBar, "Memory" => target.MemoryBar, "Io" => target.IoBar, _ => 0 };
        }
        Members = [];
        return target;
    }
}
