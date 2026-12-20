using System.Windows;
using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

public sealed class CardPanel : Panel
{
    public static readonly DependencyProperty FontSizeProperty = Control.FontSizeProperty.AddOwner(typeof(CardPanel),
        new FrameworkPropertyMetadata(14d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public static readonly DependencyProperty NarrowProperty = DependencyProperty.Register(
        nameof(Narrow), typeof(bool), typeof(CardPanel));

    public bool Narrow => (bool)GetValue(NarrowProperty);

    public static readonly DependencyProperty CondensedProperty = DependencyProperty.Register(
        nameof(Condensed), typeof(bool), typeof(CardPanel));

    public bool Condensed => (bool)GetValue(CondensedProperty);

    private int _columns;
    private int _rates;
    private double[] _heights = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return default;
        _rates = 0;
        while (_rates < count && InternalChildren[_rates] is ContentPresenter { Content: DashboardCard { RateKey: not null } })
            _rates++;
        int remaining = count - _rates;
        // Keep up to four readings in one row when a compact caption fits.
        const double regularWidth = 6.7;
        bool shortRow = _rates == 0 && count <= 4 && InternalChildren[0] is ContentPresenter { Content: DashboardCard };
        double cellWidth = (shortRow ? 4.5 : regularWidth) * FontSize;
        int maximum = Math.Max(1, (int)(availableSize.Width / cellWidth));
        int rows = (remaining + maximum - 1) / maximum;
        _columns = rows == 0 ? 0 : (remaining + rows - 1) / rows;
        if (_rates > 0) rows++;
        // Choose captions from the available column width, independently of the current readings.
        double widthInEm = availableSize.Width / Math.Max(_rates, _columns) / FontSize;
        bool narrow = widthInEm < 10;
        if (Narrow != narrow) SetValue(NarrowProperty, narrow);
        bool condensed = shortRow && widthInEm < regularWidth;
        if (Condensed != condensed) SetValue(CondensedProperty, condensed);
        if (_heights.Length != rows) _heights = new double[rows];
        else Array.Clear(_heights);
        for (int i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            var (row, _, width) = Cell(i, availableSize.Width);
            child.Measure(new Size(width, double.PositiveInfinity));
            _heights[row] = Math.Max(_heights[row], child.DesiredSize.Height);
        }
        return new Size(0, _heights.Sum());
    }

    private (int Row, int Column, double Width) Cell(int index, double width)
    {
        if (index < _rates) return (0, index, width / _rates);
        int row = (index - _rates) / _columns;
        int count = Math.Min(_columns, InternalChildren.Count - _rates - row * _columns);
        return (row + (_rates > 0 ? 1 : 0), (index - _rates) % _columns, width / count);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var (row, column, width) = Cell(i, finalSize.Width);
            if (i > 0 && column == 0) top += _heights[row - 1];
            InternalChildren[i].Arrange(new Rect(column * width, top, width, _heights[row]));
        }
        return finalSize;
    }
}
