using System.Windows;
using System.Windows.Controls;

namespace KeepPC.Wpf.Views;

public sealed class ProcessCaption : Panel
{
    // The scrolling table measures with unbounded width. Let the name and header
    // determine the column width, then trim the caption in that space.
    protected override Size MeasureOverride(Size constraint)
    {
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, constraint.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(0, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        bool compact = InternalChildren.Count > 1 && InternalChildren[0].DesiredSize.Width > size.Width &&
            InternalChildren[1] is TextBlock { Text.Length: > 0 };
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (i == (compact ? 1 : 0)) child.Arrange(new Rect(size));
            else child.Arrange(new Rect(0, 0, 0, 0));
        }
        return size;
    }
}
