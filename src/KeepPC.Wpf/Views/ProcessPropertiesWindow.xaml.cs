using System.Windows;
using KeepPC.Core;

namespace KeepPC.Wpf.Views;

public partial class ProcessPropertiesWindow : Window
{
    internal ProcessPropertiesWindow(Window owner, ProcessLiveEntry entry, string? path, string? isolation)
    {
        InitializeComponent();
        Owner = owner;
        DataContext = entry;
        ImagePath.Text = path ?? "Путь недоступен. Процесс мог завершиться или доступ ограничен.";
        ParentProcess.Text = entry.ParentPid <= 0 ? "Нет данных" :
            entry.ParentAlive ? $"{entry.ParentName} (PID {entry.ParentPid})" : $"PID {entry.ParentPid} · завершён";
        Started.Text = entry.StartedAtUtc?.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss") ?? "Нет данных";
        Isolation.Text = isolation ?? "Нет данных";
        Statistics.Text = $"Рабочий набор {entry.WorkingSetMb:N0} МБ · Потоки {entry.Threads} · Дескрипторы {entry.Handles?.ToString("N0") ?? "нет данных"}";
    }

    internal static void Open(DependencyObject source, ProcessLiveEntry entry)
    {
        if (Window.GetWindow(source) is not { } owner) return;
        var location = ProcessDetails.Location(entry);
        new ProcessPropertiesWindow(owner, entry, location.Path, location.Isolation).ShowDialog();
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}
