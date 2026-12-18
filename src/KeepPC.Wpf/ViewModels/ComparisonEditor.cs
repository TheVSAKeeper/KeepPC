using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed record ComparisonMember(ProcessInstance Key, string Name, bool Live)
{
    public string Label => Live ? $"{Name}  ·  PID {Key.Pid}" : $"{Name}  ·  не запущен или не выбран";
}

public sealed partial class ComparisonEditor : ObservableObject
{
    private readonly ProcessSelection _selection;
    private readonly Action _changed;
    private IReadOnlyList<ProcessLiveEntry> _entries = [];
    [ObservableProperty] private ComparisonMember[] _members = [];
    [ObservableProperty] private ComparisonMember[] _candidates = [];
    [ObservableProperty] private bool _expanded;
    [ObservableProperty] private ComparisonMember? _target;
    [ObservableProperty] private string _search = "";

    internal ComparisonEditor(ProcessSelection selection, Action changed)
    {
        _selection = selection;
        _changed = changed;
    }

    internal void Update(IReadOnlyList<ProcessLiveEntry> entries)
    {
        _entries = entries;
        if (!Members.SequenceEqual(_selection.Members))
        {
            Members = _selection.Members.ToArray();
            if (Members.Any(m => !m.Live)) Expanded = true;
            if (Target != null && !Members.Contains(Target)) Cancel();
        }
        if (Target != null) Filter();
    }

    partial void OnSearchChanged(string value) => Filter();

    private void Filter()
    {
        if (Target == null) return;
        var query = Search.Trim();
        var choices = _entries.Where(e => ProcessInstance.From(e) is { } key && !_selection.Compared(key) &&
                (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || e.Pid.ToString().Contains(query)))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Pid)
            .Select(e => new ComparisonMember(ProcessInstance.From(e)!.Value, e.Name, true)).ToArray();
        if (!Candidates.SequenceEqual(choices)) Candidates = choices;
    }

    [RelayCommand]
    private void Remove(ComparisonMember member)
    {
        if (_selection.Edit(member.Key, null)) _changed();
    }

    [RelayCommand]
    private void Begin(ComparisonMember member)
    {
        Target = member;
        Search = "";
        Filter();
    }

    [RelayCommand]
    private void Cancel()
    {
        Target = null;
        Candidates = [];
        Search = "";
    }

    [RelayCommand]
    private void Replace(ComparisonMember candidate)
    {
        if (Target == null || _entries.FirstOrDefault(e => ProcessInstance.From(e) == candidate.Key) is not { } entry ||
            !_selection.Edit(Target.Key, entry)) return;
        Cancel();
        _changed();
    }
}
