using System.Windows.Controls;
using System.Windows;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class SensorsView : UserControl, IView<SensorsViewModel>
{
    public SensorsView() => InitializeComponent();

    private void ResizeTiles(object sender, SizeChangedEventArgs args)
    {
        var items = (ItemsControl)sender;
        items.Tag = Math.Max(1, (int)(args.NewSize.Width / 188));
    }
}
