using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.ViewModels;

public sealed class AboutViewModel : ObservableObject
{
    public string Version => $"KeepPC {typeof(App).Assembly.GetName().Version?.ToString(3)}";
    public string Framework => $"KeepShell {typeof(ThemeManager).Assembly.GetName().Version?.ToString(3)}";
}
