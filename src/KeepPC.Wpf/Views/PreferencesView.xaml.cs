using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class PreferencesView : UserControl, IView<PreferencesViewModel>
{
    public PreferencesView() => InitializeComponent();
}
