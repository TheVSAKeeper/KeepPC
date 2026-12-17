using System.Windows.Controls;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class DashboardView : UserControl, IView<DashboardViewModel>
{
    public DashboardView() => InitializeComponent();

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Seek(Graph.Hit(e.GetPosition(Graph), vm.LastIndex).Sample);
    }

    private void Hover(object sender, MouseEventArgs e)
    {
        if (DataContext is not DashboardViewModel vm) return;
        var hit = Graph.Hit(e.GetPosition(Graph), vm.LastIndex);
        vm.Hover(hit.Sample, hit.Processor);
    }

    private void LeaveGraph(object sender, MouseEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) vm.Hover(null);
    }
}
