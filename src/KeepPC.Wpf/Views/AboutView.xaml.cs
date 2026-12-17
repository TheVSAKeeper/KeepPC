using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class AboutView : UserControl, IView<AboutViewModel>
{
    public AboutView() => InitializeComponent();
}
