using System.Windows.Controls;
using System.Windows.Data;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;
using KeepShell.Views.Controls;

namespace KeepPC.Wpf.Views;

public sealed class DeferredPageView : Decorator, IView<DeferredPage>
{
    public DeferredPageView()
    {
        var presenter = new ScreenPresenter();
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding("DataContext.Content") { Source = this });
        Child = presenter;
    }
}
