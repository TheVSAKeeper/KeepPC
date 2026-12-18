using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class FeatureGuideView : UserControl, IView<FeatureGuideViewModel>
{
    public FeatureGuideView() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is FeatureGuideViewModel model) model.Open();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
        e.Handled = true;
    }

    private void OnClearFilters(object sender, RoutedEventArgs e) => SearchBox.Focus();

    private void OnAnnouncement(object sender, DataTransferEventArgs e)
    {
        if (sender is TextBlock { IsVisible: true, Text.Length: > 0 } text && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
