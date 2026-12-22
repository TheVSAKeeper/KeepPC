using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed record ChartSeries(string BrushKey, IReadOnlyList<double?> Values,
    IReadOnlyList<double?> Secondary, double Maximum, int Cursor)
{
    internal double? Limit { get; init; }
    internal bool SpeedScale { get; init; }
    internal double? SpeedMark => SpeedScale ? Maximum / 2 : null;

    internal static double SpeedMaximum(double? peak)
    {
        if (peak is not (> 0 and < double.PositiveInfinity)) return 1;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(peak.Value)));
        ReadOnlySpan<double> steps = [1, 1.5, 2, 2.5, 3, 4, 5, 7.5, 10];
        foreach (double step in steps)
        {
            double maximum = step * unit;
            if (maximum >= peak.Value && double.IsFinite(maximum)) return maximum;
        }
        return peak.Value;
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
