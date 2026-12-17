using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Diagnostics;

namespace KeepPC.Wpf.ViewModels;

public sealed class CollectorCard(DashboardViewModel dashboard) : ObservableObject, IDiagnosticsCard
{
    public string Title => "Сборщик KeepPC";
    public DiagnosticsCardState State => dashboard.Disconnected ? DiagnosticsCardState.Error :
        dashboard.Report?.LatestAvailableUtc == null ? DiagnosticsCardState.Unknown : DiagnosticsCardState.Ok;
    public ICommand? Command => null;
    public string? CommandCaption => null;
    public IReadOnlyList<DiagnosticsCardRow> Rows => dashboard.Report is { } report ?
    [
        new("Последний замер", report.LatestAvailableUtc?.LocalDateTime.ToString("HH:mm:ss") ?? "—"),
        new("Интервал", $"{report.Period.TotalSeconds:0.#} с"),
        new("История", $"{report.Retention.TotalMinutes:0.#} мин"),
        new("Номер замера", report.LastSequence.ToString())
    ] : [new("Состояние", dashboard.Status)];

    public void SetActive(bool active)
    {
        dashboard.PropertyChanged -= OnSample;
        if (active) dashboard.PropertyChanged += OnSample;
    }

    private void OnSample(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(dashboard.Report))
            OnPropertyChanged(string.Empty);
    }
}
