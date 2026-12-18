using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Views;

public partial class PreferencesView : UserControl, IView<PreferencesViewModel>
{
    public PreferencesView()
    {
        InitializeComponent();
        Loaded += FocusGuideSection;
    }

    private void FocusGuideSection(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PreferencesViewModel { GuideSectionToFocus: { } section } model) return;
        model.GuideSectionToFocus = null;
        if (model.Sections.Selected != section || Content is not Grid layout) return;

        foreach (var scroll in layout.Children.OfType<ScrollViewer>()) scroll.ScrollToTop();
        if (FindSectionButton(layout, section) is not { } button) return;
        button.BringIntoView();
        button.Focus();
    }

    private static Button? FindSectionButton(DependencyObject parent, object section)
    {
        if (parent is Button button && ReferenceEquals(button.CommandParameter, section)) return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (FindSectionButton(VisualTreeHelper.GetChild(parent, i), section) is { } match) return match;
        }
        return null;
    }
}
