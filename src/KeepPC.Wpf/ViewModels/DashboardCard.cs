using CommunityToolkit.Mvvm.ComponentModel;

namespace KeepPC.Wpf.ViewModels;

public sealed class DashboardCard : ObservableObject
{
    private ResourceCard _reading;

    internal DashboardCard(ResourceCard reading) => _reading = reading;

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
        if (reading.Title != Title || reading.Caption != Caption || reading.Primary != Primary ||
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
