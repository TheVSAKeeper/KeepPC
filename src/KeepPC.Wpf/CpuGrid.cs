using System.Windows.Media;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal static class CpuGrid
{
    internal static int[] Slots(IReadOnlyList<ProcessorSeries> processors) =>
        Enumerable.Range(0, processors.Count)
            .GroupBy(index => (Core: processors[index].Affinity?.Core, Unknown: processors[index].Affinity == null ? index : -1))
            .SelectMany(group => group).ToArray();

    internal static bool Related(ProcessorSeries source, ProcessorSeries other, bool sharedL3) =>
        sharedL3 ? source.Affinity?.L3Group is int group && other.Affinity?.L3Group == group
            : source.Affinity is { } core && other.Affinity?.Core == core.Core;

    internal static long? Key(ProcessorSeries processor, CpuGridTintMode mode) => mode switch
    {
        CpuGridTintMode.ByL3Size => processor.Affinity?.L3Bytes,
        CpuGridTintMode.ByCoreType => processor.Affinity?.EfficiencyClass,
        CpuGridTintMode.ByL3Group => processor.Affinity?.L3Group,
        _ => null
    };

    internal static CpuGridTintMode Resolve(IReadOnlyList<ProcessorSeries> processors, CpuGridTintMode mode)
    {
        if (mode != CpuGridTintMode.Auto) return mode;
        if (Differs(CpuGridTintMode.ByL3Size)) return CpuGridTintMode.ByL3Size;
        if (Differs(CpuGridTintMode.ByCoreType)) return CpuGridTintMode.ByCoreType;
        return Differs(CpuGridTintMode.ByL3Group) ? CpuGridTintMode.ByL3Group : CpuGridTintMode.None;

        bool Differs(CpuGridTintMode candidate)
        {
            long? first = null;
            foreach (var processor in processors)
            {
                if (Key(processor, candidate) is not long key) continue;
                if (first.HasValue && first != key) return true;
                first = key;
            }
            return false;
        }
    }

    internal static Pen GridPen(Brush brush)
    {
        if (!brush.IsFrozen && brush.CanFreeze) brush = (Brush)brush.GetAsFrozen();
        var pen = new Pen(brush, 1);
        if (brush.IsFrozen) pen.Freeze();
        return pen;
    }

    internal static Pen[] GridPens(Brush grid, Brush[] accents, int count, CpuGridTintStrength strength)
    {
        double weight = strength switch
        {
            CpuGridTintStrength.Strong => 0.54,
            CpuGridTintStrength.Moderate => 0.34,
            _ => 0.19
        };
        var pens = new Pen[count];
        for (int i = 0; i < pens.Length; i++)
        {
            Brush brush = grid;
            double position = count <= accents.Length ? i : i * (double)accents.Length / count;
            int first = (int)position;
            if (grid is SolidColorBrush baseBrush && accents[first] is SolidColorBrush accent &&
                accents[(first + 1) % accents.Length] is SolidColorBrush next)
            {
                var (a, b, c) = (baseBrush.Color, accent.Color, next.Color);
                double portion = position - first;
                double Blend(double start, double end, double neighbor) =>
                    start + (end + (neighbor - end) * portion - start) * weight;
                byte Mix(byte start, byte end, byte neighbor) => (byte)Math.Round(Blend(start, end, neighbor));
                brush = new SolidColorBrush(Color.FromArgb(Mix(a.A, b.A, c.A), Mix(a.R, b.R, c.R),
                    Mix(a.G, b.G, c.G), Mix(a.B, b.B, c.B)))
                {
                    Opacity = Blend(baseBrush.Opacity, accent.Opacity, next.Opacity)
                };
                brush.Freeze();
            }
            pens[i] = GridPen(brush);
        }
        return pens;
    }
}
