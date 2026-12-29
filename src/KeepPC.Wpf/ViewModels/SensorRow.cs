using CommunityToolkit.Mvvm.ComponentModel;
using KeepPC.Core;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed class SensorRow(string deviceId, string device, SensorValue sensor, bool slow) : ObservableObject
{
    private readonly (int Order, PackIconLucideKind Icon, string Brush) _style = SensorTile.Style(deviceId);
    internal string DeviceId => deviceId;
    internal int Order => _style.Order;
    public PackIconLucideKind Icon => _style.Icon;
    public string BrushKey => _style.Brush;
    internal double? Number { get; private set; }
    internal IReadOnlyList<(long Sequence, DateTimeOffset Time, double? Value)> History => _history;
    public long Revision { get; private set => SetProperty(ref field, value); }
    public string LimitLabel => _limit is double limit ? $"Предел {sensor.Format(limit)} {Unit}" : "";
    public string Reading => $"{Current} {Unit}";
    public string Range
    {
        get
        {
            if (Number is not double current) return "Нет показания";
            if (_limit is not double limit) return $"Мин. {Minimum}    Макс. {Maximum}";
            double difference = limit - current;
            if (Math.Abs(difference) < 0.05) return $"Предел {sensor.Format(limit)} {Unit}";
            return (difference > 0 ? "До предела " : "Выше предела на ") + sensor.Format(Math.Abs(difference)) + " " + Unit;
        }
    }
    private TimeSpan _gap;
    internal bool BreakBefore(int index) => IsGap(_history[index - 1].Time, _history[index].Time, _gap);

    private static bool IsGap(DateTimeOffset previous, DateTimeOffset time, TimeSpan gap) =>
        time < previous || time - previous > gap;
    private readonly List<(long Sequence, DateTimeOffset Time, double? Value)> _history = [];
    private double? _limit;
    private long _displayed;
    internal bool Slow => slow;
    internal long Last => _history.Count == 0 ? 0 : _history[^1].Sequence;
    public string Device => device;
    public string Name => sensor.Name;
    public string Unit => sensor.Unit;
    public string Caption => $"{Name}, {Unit}";
    public string Description => $"{Device} · {Caption} · {Current}";
    public bool First { get; internal set => SetProperty(ref field, value); }
    public string Current { get; private set => SetProperty(ref field, value); } = "–";
    public string Minimum { get; private set => SetProperty(ref field, value); } = "–";
    public string Maximum { get; private set => SetProperty(ref field, value); } = "–";
    public string Average { get; private set => SetProperty(ref field, value); } = "–";
    public bool Warning { get; private set => SetProperty(ref field, value); }
    public string Detail => $"{Device} · {Name}   {Current} {Unit}" +
        (_limit is double limit ? $"   ·   Предел {sensor.Format(limit)} {Unit}" : "");
    public string Time => _history.Count == 0 ? "" : $"{_history[^1].Time.LocalDateTime:HH:mm:ss}";

    internal void Add(long sequence, DateTimeOffset time, SensorValue reading)
    {
        if (sequence <= Last) return;
        _limit = reading.Limit;
        _history.Add((sequence, time, reading.Value is double v && double.IsFinite(v) ? v : null));
    }

    internal bool Update(long first, long latest, TimeSpan period)
    {
        _gap = (slow ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(2)) + 2 * period;
        int count = 0;
        while (count < _history.Count && _history[count].Sequence < first) count++;
        if (count > 0) _history.RemoveRange(0, count);
        if (_history.Count == 0) return false;
        if (count == 0 && _displayed == latest && latest > 0) return true;
        _displayed = latest;
        var number = Number = Last == latest ? _history[^1].Value : null;
        Warning = number >= _limit && Unit == "°C";
        string current = sensor.Format(number);
        if (Current != current)
        {
            Current = current;
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(Reading));
        }
        double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0;
        int n = 0;
        foreach (var sample in _history)
        {
            if (sample.Value is not double value) continue;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            sum += value;
            n++;
        }
        Minimum = sensor.Format(min);
        Maximum = sensor.Format(max);
        Average = sensor.Format(n == 0 ? null : sum / n);
        OnPropertyChanged(nameof(LimitLabel));
        OnPropertyChanged(nameof(Range));
        OnPropertyChanged(nameof(Time));
        Revision++;
        return true;
    }

    internal ChartSeries Plot()
    {
        var samples = _history.ToArray();
        double floor = 0, peak = 0;
        foreach (var item in samples)
        {
            if (item.Value is not double value) continue;
            floor = Math.Min(floor, value);
            peak = Math.Max(peak, value);
        }
        var values = Array.ConvertAll(samples, item => item.Value - floor);
        var gap = _gap;
        return new(BrushKey, values, [], ChartSeries.UpperBound(peak - floor, _limit - floor), values.Length - 1)
        {
            Timestamp = i => samples[i].Time.LocalDateTime.ToString("HH:mm:ss"),
            Label = i => $"{sensor.Format(samples[i].Value)} {Unit}",
            BreakBefore = i => i > 0 && IsGap(samples[i - 1].Time, samples[i].Time, gap)
        };
    }
}
