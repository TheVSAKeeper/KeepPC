using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class ProcessesView : UserControl, IView<ProcessesViewModel>
{
    public ProcessesView() => InitializeComponent();
}
