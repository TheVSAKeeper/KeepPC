using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Bootstrap;
using System.ComponentModel;

namespace KeepPC.Wpf.ViewModels;

public static class ProcessRate
{
    private static readonly string[] Units = ["Б/с", "КБ/с", "МБ/с", "ГБ/с", "ТБ/с"];

    public static string Bytes(double? value)
    {
        if (value is not double rate) return "–";
        int unit = 0;
        while (rate >= 1024 && unit < Units.Length - 1) { rate /= 1024; unit++; }
        return $"{rate:0.0} {Units[unit]}";
    }
}

public sealed class ProcessColumn : ObservableObject
{
    public string Key { get; }
    public string Title { get; }
    public string Hint { get; }
    private int _width;
    public int DefaultWidth { get; }
    public int Width
    {
        get => _width;
        set
        {
            if (SetProperty(ref _width, Math.Max(value, 48)))
                _store?.SetInt($"wpf.processes.{Key}Width", _width);
        }
    }
    public bool DefaultVisible { get; }
    public bool SupportsPercent => Key is "Memory" or "Disk" or "Network";
    public string Caption => Key switch
    {
        "Pid" => "PID",
        "Memory" when !Percent => "ОЗУ, МБ",
        "Handles" => "Дескр.",
        "Io" => "Ввод/выв.",
        "Trend" => "Тенденция",
        "Power" => "Активность ЦП",
        _ => Title
    };
    private readonly Action _changed;
    private readonly ISettingsStore? _store;
    private bool _visible;
    private bool _percent;
    private ListSortDirection? _direction;
    private string? _total;
    public ListSortDirection? Direction { get => _direction; set => SetProperty(ref _direction, value); }
    public string? Total { get => _total; set => SetProperty(ref _total, value); }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (!SetProperty(ref _visible, value)) return;
            _store?.SetInt($"wpf.processes.{Key}", value ? 1 : 0);
            _changed();
        }
    }

    public bool Percent
    {
        get => _percent;
        set
        {
            if (!SupportsPercent || !SetProperty(ref _percent, value)) return;
            _store?.SetInt($"wpf.processes.{Key}Percent", value ? 1 : 0);
            OnPropertyChanged(nameof(Caption));
            _changed();
        }
    }

    internal ProcessColumn(string key, string title, int width, ISettingsStore? store, Action changed,
        bool visible = false, string? hint = null)
    {
        Key = key;
        Title = title;
        DefaultWidth = width;
        _width = Math.Max(store?.GetInt($"wpf.processes.{key}Width", width) ?? width, 48);
        Hint = hint ?? title;
        DefaultVisible = visible;
        _store = store;
        _changed = changed;
        _visible = (store?.GetInt($"wpf.processes.{key}", visible ? 1 : 0) ?? (visible ? 1 : 0)) == 1;
        _percent = SupportsPercent && store?.GetInt($"wpf.processes.{key}Percent", 0) == 1;
    }

    internal static ProcessColumn[] Create(ISettingsStore? store, Action changed) =>
    [
        new("Type", "Тип", 166, store, changed),
        new("Status", "Состояние", 146, store, changed),
        new("Publisher", "Издатель", 200, store, changed, hint: "Компания из свойств файла"),
        new("Pid", "ИД процесса", 68, store, changed, true),
        new("Image", "Имя процесса", 180, store, changed),
        new("Command", "Командная строка", 340, store, changed, hint: "Может содержать секреты. Только в окне KeepPC"),
        new("Cpu", "ЦП", 76, store, changed, true),
        new("Memory", "Память", 96, store, changed, true, "Рабочий набор или доля физической памяти"),
        new("Disk", "Диск", 130, store, changed, hint: "Чтение и запись на диске или доля от скорости всех измеренных процессов"),
        new("Network", "Сеть", 144, store, changed, hint: "Приём и отправка или доля трафика без повторного учёта посредников. В заголовке – скорость внешней сети"),
        new("NetworkReceive", "Приём", 136, store, changed, hint: "Скорость получения данных. В заголовке – приём на физических адаптерах"),
        new("NetworkSend", "Отправка", 136, store, changed, hint: "Скорость передачи данных. В заголовке – отправка на физических адаптерах"),
        new("Gpu", "GPU", 82, store, changed, hint: "Наиболее занятый движок GPU"),
        new("Engine", "Ядро GPU", 168, store, changed),
        new("Power", "Энергопотребление (по ЦП)", 146, store, changed, hint: "Косвенная оценка по активности ЦП в миллионах тактов в секунду"),
        new("Trend", "Тенденция энергопотребления (по ЦП)", 148, store, changed, hint: "Активность ЦП в миллионах тактов в секунду со сглаживанием за две минуты"),
        new("Isolation", "Изоляция", 132, store, changed, hint: "Изоляция AppContainer"),
        new("Handles", "Дескрипторы", 92, store, changed, hint: "Число открытых дескрипторов процесса или группы"),
        new("Io", "Ввод/вывод", 112, store, changed, true, "Все операции чтения и записи, включая сеть и устройства")
    ];
}

public sealed class ProcessCell(ProcessColumn column) : ObservableObject
{
    public ProcessColumn Column { get; } = column;
    public string Key => Column.Key;
    public string Text { get; internal set => SetProperty(ref field, value); } = "";
    public double Bar { get; internal set => SetProperty(ref field, value); }
}
