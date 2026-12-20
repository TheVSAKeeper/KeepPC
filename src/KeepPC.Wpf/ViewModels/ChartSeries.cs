using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed record ChartSeries(string BrushKey, IReadOnlyList<double?> Values,
    IReadOnlyList<double?> Secondary, double Maximum, int Cursor)
{
    internal double? Limit { get; init; }
    internal bool SpeedScale { get; init; }
    internal double? SpeedMark
    {
        get
        {
            if (!SpeedScale) return null;
            int end = Cursor < 0 ? Values.Count - 1 : Cursor;
            double peak = 0;
            for (int i = end; i >= 0 && i > end - 3; i--)
            {
                var first = Values[i];
                var second = i < Secondary.Count ? Secondary[i] : null;
                if (first == null && second == null) break;
                if (first is double a && double.IsFinite(a)) peak = Math.Max(peak, a);
                if (second is double b && double.IsFinite(b)) peak = Math.Max(peak, b);
                if (BreakBefore?.Invoke(i) == true) break;
            }
            if (peak < 0.2) return null;
            double half = peak / 2;
            double step = Math.Max(0.1, Math.Pow(10, Math.Floor(Math.Log10(half)) - 1));
            return Math.Round(half / step, MidpointRounding.AwayFromZero) * step;
        }
    }

    internal static double UpperBound(double? peak, double? limit)
    {
        double high = peak is > 0 and < double.PositiveInfinity ? peak.Value : 0;
        if (limit is > 0 and < double.PositiveInfinity) return Math.Max(high, limit.Value);
        return high > 0 ? high : 1;
    }

    internal Func<int, string>? Timestamp { get; init; }
    internal Func<int, bool>? BreakBefore { get; init; }
    internal Func<int, string>? Label { get; init; }
    public string Reading(int index, int processor = -1)
    {
        if (index < 0 || index >= Values.Count) return "";
        if (processor >= 0 && processor < Processors.Count)
        {
            var line = Processors[processor];
            return $"{Timestamp?.Invoke(index)}   {line.Label}   {Metric.Number(index < line.Values.Count ? line.Values[index] : null)} %";
        }
        return $"{Timestamp?.Invoke(index)}   {Label?.Invoke(index)}";
    }
    public IReadOnlyList<ProcessorSeries> Processors { get; init; } = [];
}

public sealed record ProcessorSeries(int Group, int Number, IReadOnlyList<double?> Values)
{
    internal long LastSeen { get; set; }
    public CoreAffinity? Affinity { get; init; }
    public string Label => (Group == 0 ? $"ЦП {Number}" : $"ЦП {Group}:{Number}") +
        (Affinity is { } core ? $" · Ядро {core.Core}" : "");
    public string Cache => Affinity?.L3Bytes is long bytes
        ? $"L3 {bytes / 1048576d:0.##} МБ" + (Affinity.Stacked ? " 3D V-Cache" : "") : "";

    internal string TopologyLabel(CpuGridTintMode mode)
    {
        var detail = mode switch
        {
            CpuGridTintMode.ByCoreType when Affinity?.EfficiencyClass is byte efficiency => $"Класс {efficiency}",
            CpuGridTintMode.ByL3Group when Affinity?.L3Group is int group => $"Группа L3 {group + 1}",
            _ => ""
        };
        var cache = Cache;
        return detail.Length == 0 ? cache : cache.Length == 0 ? detail : $"{cache} · {detail}";
    }
}
