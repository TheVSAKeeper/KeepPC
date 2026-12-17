using System.Windows.Controls;

namespace KeepPC.Wpf.Views;

public sealed class RequiredSegments : ListBox
{
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        // Ctrl+click can clear a single selection even when the setting requires a value.
        if (SelectedIndex < 0 && e.RemovedItems.Count == 1 && Items.Contains(e.RemovedItems[0]))
        {
            SetCurrentValue(SelectedItemProperty, e.RemovedItems[0]);
            return;
        }

        base.OnSelectionChanged(e);
    }
}
