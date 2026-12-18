using System.Windows;
using System.Windows.Controls;
using KeepPC.Core;
using KeepShell.Bootstrap;
using KeepShell.Views.Controls;

namespace KeepPC.Wpf.Views;

public partial class ProcessPropertiesWindow : Window
{
    internal ProcessPropertiesWindow(Window owner, ProcessLiveEntry entry, ProcessProfile profile)
    {
        InitializeComponent();
        WindowChromeTheming.Attach(this);
        Owner = owner;
        DataContext = entry;
        Title = $"Свойства процесса · {entry.Name}";
        AppIcon.Source = profile.File?.Icon;
        if (AppIcon.Source != null) Fallback.Visibility = Visibility.Collapsed;
        var time = entry.StartedAtUtc?.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss") ?? "нет данных";
        Identity.Text = $"PID {entry.Pid}   ·   Время запуска {time}";
        Product.Text = string.Join("  ·  ", new[] { profile.File?.Description, profile.File?.Publisher, profile.File?.Version }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (Product.Text.Length == 0) Product.Visibility = Visibility.Collapsed;
        ImagePath.Text = profile.Path ?? "Путь недоступен. Процесс мог завершиться или доступ ограничен.";
        ParentAtSample.Text = entry.ParentPid <= 0 ? "Родитель в замере неизвестен" :
            entry.ParentAlive ? $"Запущен процессом {entry.ParentName} (PID {entry.ParentPid})" :
            $"Родительский процесс PID {entry.ParentPid} завершился до замера";
        int depth = 0;
        foreach (string parent in profile.Parents) AddNode(parent, depth++);
        if (depth == 0 && entry.ParentPid > 0 && entry.ParentAlive)
            AddNode($"{entry.ParentName}  ·  PID {entry.ParentPid}  ·  на момент замера", depth++);
        AddNode($"{entry.Name}  ·  PID {entry.Pid}", depth, true);
        foreach (string child in profile.Children) AddNode(child, depth + 1);
        Status.Text = profile.Live
            ? $"Доступно дочерних процессов {profile.Children.Count}   ·   Изоляция {profile.Isolation ?? "неизвестна"}"
            : "Текущая иерархия недоступна. Показаны сведения из замера.";
        Statistics.ItemsSource = ProcessProfile.Statistics(entry);
    }

    private void AddNode(string text, int depth, bool current = false)
    {
        var panel = new DockPanel { Margin = new Thickness(depth * 16, 3, 0, 3) };
        var icon = new VectorIcon
        {
            Kind = depth == 0 ? MahApps.Metro.IconPacks.PackIconLucideKind.AppWindow :
            MahApps.Metro.IconPacks.PackIconLucideKind.CornerDownRight,
            Width = 15,
            Height = 15,
            Margin = new Thickness(0, 0, 8, 0)
        };
        panel.Children.Add(icon);
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (current)
        {
            label.FontWeight = FontWeights.SemiBold;
            label.SetResourceReference(TextBlock.ForegroundProperty, "Accent.Text");
        }
        panel.Children.Add(label);
        Tree.Children.Add(panel);
    }

    internal static async Task OpenAsync(DependencyObject source, ProcessLiveEntry entry)
    {
        if (Window.GetWindow(source) is not { } owner) return;
        var profile = await Task.Run(() => ProcessProfile.Read(entry));
        if (owner.IsVisible && owner.IsEnabled) new ProcessPropertiesWindow(owner, entry, profile).ShowDialog();
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}
