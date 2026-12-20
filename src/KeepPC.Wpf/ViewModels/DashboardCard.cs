using CommunityToolkit.Mvvm.ComponentModel;

namespace KeepPC.Wpf.ViewModels;

public sealed record ResourceCard(string Title, string Value, bool Primary = false, bool Compact = false,
    string? ShortTitle = null, string? DisplayValue = null, bool Descriptive = false)
{
    public string? RateKey { get; init; }
    public string Caption => ShortTitle ?? Title;
    private string Reading => DisplayValue ?? Value;
    public string Prefix => Reading.StartsWith("≈ ", StringComparison.Ordinal) ? "≈ " : "";
    public string Unit { get; } = UnitOf(DisplayValue ?? Value);
    private static string UnitOf(string value) => value.LastIndexOf(' ') is > 0 and var split &&
        value[(split + 1)..] is "%" or "МГц" or "об/мин" or "ГГц" or "ГБ" or "МБ" or "КБ" or "°C" or "мс" or "оп/с"
            or "Б/с" or "КБ/с" or "МБ/с" or "ГБ/с" or "ТБ/с" or "бит/с" or "кбит/с" or "Мбит/с" or "Гбит/с"
        ? value[split..] : "";
    public string Amount => Reading[Prefix.Length..^Unit.Length];
}

public sealed class DashboardCard : ObservableObject
{
    private ResourceCard _reading;

    internal DashboardCard(ResourceCard reading) => _reading = reading;

    public string? RateKey => _reading.RateKey;
    public string Title => _reading.Title;
    public string Caption => _reading.Caption;
    public bool Primary => _reading.Primary;
    public bool Compact => _reading.Compact;
    public bool Descriptive => _reading.Descriptive;
    public string Value => _reading.Value;
    public string Prefix => _reading.Prefix;
    public string Amount => _reading.Amount;
    public string Unit => _reading.Unit;

    internal DashboardCard Update(ResourceCard reading)
    {
        var old = _reading;
        if (reading == old) return this;
        if (reading.RateKey != RateKey || reading.Title != Title || reading.Caption != Caption || reading.Primary != Primary ||
            reading.Compact != Compact || reading.Descriptive != Descriptive)
            return new(reading);

        _reading = reading;
        if (old.Value != Value) OnPropertyChanged(nameof(Value));
        if (old.Prefix != Prefix) OnPropertyChanged(nameof(Prefix));
        if (old.Unit != Unit) OnPropertyChanged(nameof(Unit));
        if (old.Amount != Amount) OnPropertyChanged(nameof(Amount));
        return this;
    }
}
