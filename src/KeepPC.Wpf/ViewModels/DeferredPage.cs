using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace KeepPC.Wpf.ViewModels;

public abstract class DeferredPage : ObservableObject
{
    public abstract ObservableObject Content { get; }
}

public sealed class DeferredPage<T>(IServiceProvider provider) : DeferredPage where T : ObservableObject
{
    public override ObservableObject Content => provider.GetRequiredService<T>();
}
