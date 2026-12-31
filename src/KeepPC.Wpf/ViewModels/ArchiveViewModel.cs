using System.Diagnostics;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

internal sealed record ArchiveRow(ProcessLiveEntry Entry, double? Reading, HistoryMeasure Measure)
{
    public string Name => Entry.Name;
    public string Title => $"{Name} · PID {Pid}";
    public string Pid => Entry.Pid.ToString();
    public string Value => Measure.Format(Reading);
    public string Description => $"{Title}\n{Measure.Title}   {Value}\nОЗУ   {Entry.WorkingSetMb:0.#} МиБ" +
        (Entry.StartedAtUtc is { } start ? $"\nЗапуск   {start.LocalDateTime:dd.MM.yyyy HH:mm:ss}" : "");
}

internal sealed record ArchiveChoice(ArchiveMinute Minute)
{
    public string Title => $"{Minute.FirstUtc.LocalDateTime:HH:mm:ss}";
    public string Detail => $"{Title} – {Minute.LastUtc.LocalDateTime:HH:mm:ss} · {Minute.Count} замеров";
}

internal sealed partial class ArchiveViewModel(HistoryArchive archive, bool recording) : ObservableObject
{
    private Action? _cancel;
    private ArchiveSample[] _samples = [];
    private DateOnly? _day;
    private ArchiveChoice? _minute;
    private int _cursor;
    private string? _message;
    private string _search = "";
    private bool _notifying;
    private HistoryMeasure _measure = HistoryMeasure.All[0];

    public IReadOnlyList<HistoryMeasure> Measures { get; } = HistoryMeasure.All.Where(m =>
        m.Key is ProcessMetric.Cpu or ProcessMetric.WorkingSet or ProcessMetric.Gpu or ProcessMetric.Disk or ProcessMetric.Network).ToArray();
    public DateOnly[] Days { get; private set; } = [];
    public ArchiveChoice[] Minutes { get; private set; } = [];
    public ArchiveRow[] Rows { get; private set; } = [];
    public ChartSeries? Daily { get; private set; }
    public ChartSeries? Detail { get; private set; }
    public int Last => Math.Max(0, _samples.Length - 1);
    public bool HasData => _samples.Length != 0;
    public string Start => Minutes.FirstOrDefault()?.Title ?? "";
    public string End => Minutes.LastOrDefault()?.Title ?? "";
    public string Time => HasData ? _samples[_cursor].CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss") : "";
    public string Reading => HasData ? _measure.Format(Detail?.Values[_cursor]) : "";
    public string Peak => Daily?.Values.Max() is double peak ? $"Пик дня   {_measure.Format(peak)}" : "Нет измерений";
    public string Status => _message ?? archive.Warning ?? (HasData
        ? $"{Rows.Length} из {_samples[_cursor].ProcessCount} процессов" + (recording ? "" : " · Запись отключена")
        : recording ? "Архив за 30 дней пока пуст. Замеры появятся после завершения минуты." : "Запись архива отключена в настройках сбора данных.");
    public string Hint => _measure.Network
        ? "На графике внешний трафик компьютера. В списке трафик процессов, включая посредников."
        : "На графике нагрузка компьютера. В списке процессы в выбранный момент.";

    public DateOnly? Day
    {
        get => _day;
        set
        {
            if (_notifying || value == null || value == _day) return;
            _day = value;
            _ = LoadAsync();
        }
    }

    public ArchiveChoice? Minute
    {
        get => _minute;
        set
        {
            if (_notifying || value == null || value == _minute) return;
            _minute = value;
            _ = RequestAsync(false);
        }
    }

    public HistoryMeasure Measure
    {
        get => _measure;
        set
        {
            if (_notifying || value == null || value == _measure) return;
            _measure = value;
            RefreshCharts();
            Filter();
            Notify();
        }
    }

    public int Cursor
    {
        get => _cursor;
        set
        {
            if (_notifying || value < 0 || value >= _samples.Length || value == _cursor) return;
            _cursor = value;
            if (Detail != null) Detail = Detail with { Cursor = value };
            Filter();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Time));
            OnPropertyChanged(nameof(Reading));
            OnPropertyChanged(nameof(Detail));
        }
    }

    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value)) Filter(); }
    }

    private double? Value(ArchiveMinute m) => _measure.Key switch
    {
        ProcessMetric.Cpu => m.CpuPeak,
        ProcessMetric.WorkingSet => m.MemoryPeakGb * 1024,
        ProcessMetric.Disk => m.DiskPeakMbPerSec * 1048576,
        ProcessMetric.Gpu => m.GpuPeak,
        _ => m.NetworkPeakBitsPerSec
    };

    private double? Value(ArchiveSample s) => _measure.Key switch
    {
        ProcessMetric.Cpu => s.Cpu.ProcessorTimePct,
        ProcessMetric.WorkingSet => s.Memory.UsedGb * 1024,
        ProcessMetric.Disk => s.DiskMbPerSec * 1048576,
        ProcessMetric.Gpu => s.GpuPct,
        _ => s.Devices.ExternalNetwork.TotalBps
    };

    private double? Value(ProcessLiveEntry p) => _measure.Key switch
    {
        ProcessMetric.Cpu => Diagnostics.RankedCpu(p.Pid, p.CpuRate),
        ProcessMetric.WorkingSet => p.WorkingSetMb,
        ProcessMetric.Disk => p.DiskBytesPerSec,
        ProcessMetric.Gpu => p.Gpu?.Busy,
        _ => p.NetworkBitsPerSec
    };

    private void Filter()
    {
        Rows = HasData ? _samples[_cursor].Processes
            .Where(p => _search.Length == 0 || p.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(_search, StringComparison.Ordinal))
            .Select(p => new ArchiveRow(p, Value(p), _measure)).OrderByDescending(r => r.Reading).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray() : [];
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Status));
    }

    private void RefreshCharts()
    {
        var metric = _measure;
        double? limit = metric.Key is ProcessMetric.Cpu or ProcessMetric.Gpu ? 100 : null;
        var minutes = Minutes;
        var peaks = minutes.Select(m => Value(m.Minute)).ToArray();
        Daily = minutes.Length == 0 ? null : new(metric.Brush, peaks, [], ChartSeries.UpperBound(peaks.Max(), limit),
            Math.Max(0, Array.IndexOf(minutes, _minute)))
        {
            Timestamp = i => minutes[i].Title,
            Label = i => metric.Format(peaks[i]),
            BreakBefore = i => i > 0 && (minutes[i].Minute.SessionId != minutes[i - 1].Minute.SessionId ||
                minutes[i].Minute.FirstUtc - minutes[i - 1].Minute.LastUtc > TimeSpan.FromMinutes(1) ||
                minutes[i].Minute.FirstUtc < minutes[i - 1].Minute.LastUtc)
        };
        var samples = _samples;
        var values = samples.Select(Value).ToArray();
        Detail = !HasData ? null : new(metric.Brush, values, [], ChartSeries.UpperBound(values.Max(), limit), _cursor)
        {
            Timestamp = i => samples[i].CapturedAtUtc.LocalDateTime.ToString("HH:mm:ss"),
            Label = i => metric.Format(values[i]),
            BreakBefore = i => i > 0 && samples[i].CapturedAtUtc - samples[i - 1].CapturedAtUtc > samples[i].Elapsed * 1.5
        };
    }

    [RelayCommand]
    private void SeekPeak()
    {
        if (Daily?.Values.Max() is not double peak) return;
        var item = Minutes.First(m => Value(m.Minute) == peak);
        if (Minute != item) Minute = item;
        else if (HasData) Cursor = Array.FindIndex(_samples, p => Value(p) == peak);
    }

    internal void Cancel()
    {
        _cancel?.Invoke();
        _cancel = null;
    }

    internal Task EnsureAsync() => _cancel == null && !HasData ? LoadAsync() : Task.CompletedTask;

    [RelayCommand]
    internal Task LoadAsync() => RequestAsync(true);

    private async Task RequestAsync(bool refresh)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        Action cancel = request.Cancel;
        _cancel = cancel;
        var token = request.Token;
        _message = "Чтение архива…";
        var selected = _minute;
        long? keep = refresh && HasData && _day == selected?.Minute.Day ? _samples[_cursor].Sequence : null;
        _samples = [];
        _cursor = 0;
        if (refresh)
        {
            Minutes = [];
            _minute = null;
        }
        RefreshCharts();
        Filter();
        Notify();
        try
        {
            if (refresh)
            {
                var day = _day;
                var (days, chosen, minutes) = await Task.Run(() =>
                {
                    var available = archive.AvailableDays();
                    var date = day.HasValue && available.Contains(day.Value) ? day : available.Length > 0 ? available[0] : (DateOnly?)null;
                    var items = date == null ? [] : archive.List(date, token).Select(m => new ArchiveChoice(m)).ToArray();
                    return (available, date, items);
                }, token);
                token.ThrowIfCancellationRequested();
                Days = days;
                _day = chosen;
                Minutes = minutes;
                _minute = minutes.FirstOrDefault(m => m.Minute.FirstKey == selected?.Minute.FirstKey) ?? minutes.LastOrDefault();
            }
            if (_minute is { } choice)
            {
                var result = await Task.Run(() => archive.Read(choice.Minute), token);
                token.ThrowIfCancellationRequested();
                _samples = result;
                var previous = selected?.Minute.FirstKey == choice.Minute.FirstKey ? Array.FindIndex(result, p => p.Sequence == keep) : -1;
                _cursor = previous >= 0 ? previous : Math.Max(0, Array.FindIndex(result, p => Value(p) == Value(choice.Minute)));
            }
            _message = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or FormatException or OverflowException or NotSupportedException)
        {
            Trace.TraceError("Ошибка чтения архива за {0}: {1}", _day, ex);
            if (!token.IsCancellationRequested) _message = "Не удалось прочитать архив. Выберите другую минуту или обновите список.";
        }
        finally
        {
            if (_cancel == cancel)
            {
                _cancel = null;
                RefreshCharts();
                Filter();
                Notify();
            }
        }
    }

    private void Notify()
    {
        _notifying = true;
        try { OnPropertyChanged(string.Empty); }
        finally { _notifying = false; }
    }
}
