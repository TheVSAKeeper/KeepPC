using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

internal sealed record UsageChoice(string Title, UsagePeriod Period)
{
    public override string ToString() => Title;
}

internal sealed record UsageDetail(UsageInterval Interval)
{
    public bool HasSample => Interval.Pid > 0;
    public string Title => $"{Interval.From.LocalDateTime:dd.MM HH:mm:ss} – {Interval.Until.LocalDateTime:HH:mm:ss}";
    public string Value => Interval.State switch
    {
        UsageState.Foreground => "На переднем плане",
        UsageState.Background => "В фоне",
        UsageState.Closed => "Закрыто",
        UsageState.Gap => "Нет замеров",
        _ => "Фокус неизвестен"
    };
}

internal sealed record UsageItem(UsageRow Row, string Title)
{
    internal static string Duration(TimeSpan time) => time.TotalSeconds >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.TotalMilliseconds:0} мс";

    public string Total => Duration(Row.Total);
    public string Foreground => Row.Unknown == Row.Total ? "–" : Duration(Row.Foreground);
    public string Background => Row.Unknown == Row.Total ? "–" : Duration(Row.Background);
    public string Value => $"{Title}\nВсего {Row.Total}\nНа переднем плане {Foreground}\nВ фоне {Background}\nБез данных о фокусе {Row.Unknown}\nЗапусков {Row.Launches}";
    public string Detail => Row.Unknown > TimeSpan.Zero ? $"Фокус неизвестен {Duration(Row.Unknown)}" : "Фокус известен";
}

internal sealed partial class UsageViewModel(Func<UsagePeriod, CancellationToken, bool, Task<UsageReport>> read) : ObservableObject
{
    private Action? _request;
    private UsageReport? _report;
    private string? _message;
    private string? _identity;
    private int _index;
    public UsageChoice[] Periods { get; } =
    [
        new("Сегодня", UsagePeriod.Today), new("Вчера", UsagePeriod.Yesterday), new("7 дней", UsagePeriod.Week),
        new("30 дней", UsagePeriod.Month), new("Всё время наблюдения", UsagePeriod.All)
    ];
    public int Index
    {
        get => _index;
        set
        {
            if (value < 0 || value >= Periods.Length || value == _index) return;
            _index = value;
            _ = LoadAsync();
        }
    }

    public UsageItem[] Rows { get; private set; } = [];
    public UsageDetail[] Details { get; private set; } = [];
    public UsageItem? Selected
    {
        get;
        set
        {
            if (!SetProperty(ref field, value)) return;
            if (value != null) _identity = value.Row.Identity;
            Details = value?.Row.Intervals.Reverse().Select(i => new UsageDetail(i)).ToArray() ?? [];
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(Detail));
        }
    }
    public string Detail => Selected == null ? "" : $"{Selected.Detail} · " +
        (Details.Length == 0 ? "Подробные замеры недоступны" : "Интервалы в памяти");
    public string Status
    {
        get
        {
            if (_message != null) return _message;
            string status = _report?.From == null ? "За этот период нет наблюдений" :
                $"{_report.From?.LocalDateTime:dd.MM HH:mm:ss} – {_report.Until?.LocalDateTime:dd.MM HH:mm:ss} · Наблюдение {UsageItem.Duration(_report.Observed)}";
            if (_report?.HasGaps == true) status += " · Есть перерывы в сборе";
            if (_report?.Warning != null) status += $" · {_report.Warning}";
            return status;
        }
    }
    internal Guid SessionId => _report?.SessionId ?? Guid.Empty;

    internal void Cancel()
    {
        _request?.Invoke();
        _request = null;
    }
    internal Task EnsureAsync() => _report == null && _request == null ? LoadAsync() : Task.CompletedTask;

    [RelayCommand]
    private Task LoadAsync() => RequestAsync(false);

    internal Task ClearAsync() => RequestAsync(true);

    private async Task RequestAsync(bool clear)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        Action cancel = request.Cancel;
        _request = cancel;
        _message = clear ? "Очистка истории…" : "Чтение статистики…";
        _report = null;
        Rows = [];
        Selected = null;
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Status));
        try
        {
            var result = await read(Periods[Index].Period, request.Token, clear);
            if (request.IsCancellationRequested) return;
            _report = result;
            _message = null;
            var duplicate = result.Rows.GroupBy(r => r.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            Rows = result.Rows.Select(r => new UsageItem(r, duplicate.Contains(r.Name)
                ? $"{r.Name} · {r.Identity[..Math.Min(6, r.Identity.Length)]}" : r.Name)).ToArray();
            OnPropertyChanged(nameof(Rows));
            Selected = Rows.FirstOrDefault(r => r.Row.Identity == _identity) ?? Rows.FirstOrDefault();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            if (!request.IsCancellationRequested)
                _message = ex is InvalidOperationException ? ex.Message : "Не удалось прочитать статистику. Проверьте сборщик.";
        }
        finally
        {
            if (_request == cancel)
            {
                _request = null;
                OnPropertyChanged(nameof(Status));
            }
        }
    }
}
