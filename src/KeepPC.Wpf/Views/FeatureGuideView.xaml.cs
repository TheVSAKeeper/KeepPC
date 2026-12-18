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

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        GuideScroll.ScrollToTop();
        SearchBox.Focus();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => GuideScroll?.ScrollToTop();

    // У нижней границы короткая карточка иначе сдвигает кнопку из-под указателя.
    private void KeepReadingPosition(object sender, RoutedEventArgs e)
    {
        if (GuideScroll.VerticalOffset > 0)
            GuideBody.MinHeight = Math.Max(0, GuideScroll.VerticalOffset + GuideScroll.ViewportHeight - GuideBody.Margin.Bottom);
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource == GuideScroll && (e.VerticalOffset == 0 || e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0))
            GuideBody.MinHeight = 0;
    }

    private void OnAnnouncement(object sender, DataTransferEventArgs e)
    {
        if (sender is TextBlock { IsVisible: true, Text.Length: > 0 } text && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
