using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class ProcessComparisonView : UserControl, IView<ProcessComparison>
{
    public ProcessComparisonView() => InitializeComponent();

    private void OpenProcess(object sender, ContextMenuEventArgs args)
    {
        if (sender is not Button { DataContext: ComparisonColumn column, ContextMenu: { } menu } ||
            DataContext is not ProcessComparison comparison || !comparison.Columns.Contains(column))
        {
            args.Handled = true;
            return;
        }
        var sample = column.Sample;
        menu.Items.Clear();
        var properties = new MenuItem { Header = "Свойства…" };
        properties.Click += (_, _) => _ = ProcessPropertiesWindow.OpenAsync(this, sample.Entry, sample.Time, sample.PreferOriginal);
        menu.Items.Add(properties);
    }
}
