using System.Windows;
using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

public sealed class GraphicsPanel : Panel
{
    private int Engines => InternalChildren.Cast<FrameworkElement>().Count(c => c.DataContext is GraphicsPlot { Memory: false });
    private int Rows(int engines) => (engines + 1) / 2 + InternalChildren.Count - engines;

    protected override Size MeasureOverride(Size availableSize)
    {
        int engines = Engines;
        double height = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(availableSize.Width / Columns(i, engines), double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(0, Rows(engines) * height);
    }

    private static int Columns(int i, int engines) => i / 2 * 2 + 1 < engines ? 2 : 1;

    protected override Size ArrangeOverride(Size finalSize)
    {
        int engines = Engines;
        double height = finalSize.Height / Math.Max(1, Rows(engines));
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int columns = Columns(i, engines);
            double width = finalSize.Width / columns;
            int row = i < engines ? i / 2 : (engines + 1) / 2 + i - engines;
            InternalChildren[i].Arrange(new Rect(i % columns * width, row * height, width, height));
        }
        return finalSize;
    }
}
