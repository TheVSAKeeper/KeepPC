using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class DashboardView : UserControl, IView<DashboardViewModel>
{
    public DashboardView() => InitializeComponent();

    private int Index(MouseEventArgs e, int last) =>
        Math.Clamp((int)Math.Round(e.GetPosition(Graph).X / Math.Max(1, Graph.ActualWidth) * last), 0, last);

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Seek(Index(e, vm.LastIndex));
    }

    private void Hover(object sender, MouseEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Hover(Index(e, vm.LastIndex));
    }

    private void LeaveGraph(object sender, MouseEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Hover(null);
    }
}
