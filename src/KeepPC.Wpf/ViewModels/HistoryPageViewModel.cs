using CommunityToolkit.Mvvm.ComponentModel;

namespace KeepPC.Wpf.ViewModels;

public sealed class HistoryPageViewModel : ObservableObject
{
    private ProcessHistoryViewModel? _current;

    public object? Current => _current;

    internal void Show(ProcessHistoryViewModel view)
    {
        _current?.Close();
        _current = view;
        OnPropertyChanged(nameof(Current));
    }

    internal void Close() => _current?.Close();
}
