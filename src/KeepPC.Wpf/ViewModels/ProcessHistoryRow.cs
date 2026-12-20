using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

internal readonly record struct HistoryIdentity(int? Pid, long Start, string? Group)
{
    internal static HistoryIdentity For(ProcessStatistic stat) => stat.Pid.HasValue
        ? new(stat.Pid, stat.StartedAtUtc?.UtcTicks ?? -stat.FirstSequence, null)
        : new(null, 0, stat.Name.ToUpperInvariant());
}

public sealed class ProcessHistoryRow
{
    internal ProcessHistoryRow(ProcessStatistic statistic, ProcessStatistic? snapshot, ProcessReport report,
        HistoryMeasure measure, string? caption)
    {
        Statistic = statistic;
        AtSample = snapshot?.Average;
        Title = statistic.Pid is int pid ? $"{statistic.Name}  ·  {pid}" : statistic.Name;
        var samples = report.Samples;
        string Time(long sequence) => samples[(int)(sequence - samples[0].Sequence)].CapturedAtUtc.LocalDateTime
            .ToString(samples[0].CapturedAtUtc.LocalDateTime.Date == samples[^1].CapturedAtUtc.LocalDateTime.Date
                ? "HH:mm:ss" : "dd.MM HH:mm:ss");
        string first = Time(statistic.FirstSequence), last = Time(statistic.LastSequence);
        bool ended = statistic.LastSequence != samples[^1].Sequence;
        string? parentLabel = statistic.ParentName != null ? $"От {statistic.ParentName}" : null;
        string? origin = caption ?? parentLabel;
        Detail = origin ?? (statistic.Pid == null ? "По имени" : statistic.StartedAtUtc == null ? "Время запуска неизвестно" : $"С {first}");
        if (ended && snapshot == null)
        {
            LastSeen = last;
            if (caption == null) Detail = $"До {last}";
        }
        Average = measure.Format(statistic.Average);
        Peak = measure.Format(statistic.Peak);
        PeakTime = statistic.PeakAtUtc?.LocalDateTime.ToString("HH:mm:ss") ?? "–";
        Current = measure.Format(AtSample);
        Coverage = $"{statistic.Measured} из {statistic.Observed}";
        Total = report.TotalUnit == null ? Coverage : measure.Total(statistic.Total);
        string parent = statistic.ParentName != null ? $"\nЗапущен процессом {statistic.ParentName}  ·  PID {statistic.ParentPid}" : "";
        string start = statistic.StartedAtUtc is { } time ? $"\nЗапуск {time.LocalDateTime:dd.MM.yyyy HH:mm:ss}" : "";
        string label = string.IsNullOrEmpty(caption) ? "" : $"\n{caption}";
        string sum = report.TotalUnit == null ? "" : $"\nВсего {Total}";
        string moment = snapshot == null ? "" : $"\nВ замере {Current}";
        Value = $"{Title}{label}{start}{parent}\nВиден с {first} до {last}{moment}\nСреднее {Average}   Пик {Peak}   {PeakTime}{sum}\nИзмерений {Coverage}";
    }

    public ProcessStatistic Statistic { get; }
    internal HistoryIdentity Id => HistoryIdentity.For(Statistic);
    internal double? AtSample { get; }
    public string Title { get; }
    public string Detail { get; }
    public string? LastSeen { get; }
    public string Value { get; }
    public string Average { get; }
    public string Peak { get; }
    public string PeakTime { get; }
    public string Current { get; }
    public string Total { get; }
    public string Coverage { get; }
    public bool HasPeak => Statistic.PeakSequence.HasValue;
}
