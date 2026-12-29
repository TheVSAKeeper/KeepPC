using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class SensorsView : UserControl, IView<SensorsViewModel>
{
    public SensorsView() => InitializeComponent();
}
