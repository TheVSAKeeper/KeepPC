using System.Windows;
using System.Windows.Controls;
using KeepPC.Core;
using KeepShell.Bootstrap;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf.Views;

public partial class ProcessPropertiesWindow : Window
{
    internal ProcessPropertiesWindow(Window owner, ProcessLiveEntry entry, ProcessProfile profile,
        DateTimeOffset? sampleTime = null, bool preferOriginal = false, ProcessFamily? family = null, string? purpose = null)
    {
        InitializeComponent();
        WindowChromeTheming.Attach(this);
        Owner = owner;
        ProcessName.Text = entry.Name;
        if (purpose == null) LaunchText.Visibility = Visibility.Collapsed;
        else LaunchText.Text = purpose;
        Readings = new(entry, sampleTime, preferOriginal);
        DataContext = Readings;
        ShiftPause.Attach(this, Readings.SetShiftPause);
        Title = $"Свойства процесса · {entry.Name}";
        AppIcon.Source = profile.File?.Icon;
        if (AppIcon.Source != null) Fallback.Visibility = Visibility.Collapsed;
        var time = entry.StartedAtUtc?.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss") ?? "нет данных";
        Identity.Text = $"PID {entry.Pid}   ·   Время запуска {time}";
        Product.Text = string.Join("  ·  ", new[] { profile.File?.Description, profile.File?.Publisher, profile.File?.Version }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (Product.Text.Length == 0) Product.Visibility = Visibility.Collapsed;
        ImagePath.Text = profile.Path ?? "Путь недоступен. Процесс мог завершиться или доступ ограничен.";
        string? parent = family == null && entry.ParentAlive && entry.StartedAtUtc.HasValue
            ? entry.ParentName : family?.ParentName;
        ParentAtSample.Text = entry.ParentPid <= 0 ? "Родитель в замере неизвестен" :
            !string.IsNullOrEmpty(parent) ? $"Запущен процессом {parent} (PID {entry.ParentPid})" +
                (entry.ParentAlive ? "" : ". К этому замеру родитель завершился") :
            $"Родительский процесс PID {entry.ParentPid}. Имя не подтверждено";
        var branch = Tree;
        foreach (string ancestor in profile.Parents) branch = AddBranch(branch, ancestor);
        if (profile.Parents.Count == 0 && entry.ParentPid > 0 && !string.IsNullOrEmpty(parent))
            branch = AddBranch(branch, $"{parent}  ·  PID {entry.ParentPid}  ·  на момент замера");
        var selected = $"{entry.Name}  ·  PID {entry.Pid}";
        if (profile.Children.Count > 0)
        {
            var children = AddBranch(branch, selected, true);
            foreach (string child in profile.Children) children.Children.Add(Label(child, leaf: true));
        }
        else branch.Children.Add(Label(selected, true, leaf: true));
        Status.Text = family != null
            ? $"Цепочка запуска за период   ·   Дочерних процессов в замере {profile.Children.Count}"
            : profile.Live
            ? $"Дочерние процессы при открытии · {profile.Children.Count}   ·   Изоляция {profile.Isolation ?? "неизвестна"}"
            : "Текущая иерархия недоступна. Показаны сведения из замера.";
    }

    internal ProcessReadings Readings { get; }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("MinButton") is Button { Parent: StackPanel buttons })
            buttons.Children.Insert(0, (Button)FindResource("PauseButton"));
    }

    private static TextBlock Label(string text, bool current = false, bool leaf = false)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(leaf ? 17 : 4, 1, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        if (current)
        {
            label.FontWeight = FontWeights.SemiBold;
            label.SetResourceReference(TextBlock.ForegroundProperty, "Accent.Text");
        }
        return label;
    }

    private StackPanel AddBranch(StackPanel container, string text, bool current = false)
    {
        var children = new StackPanel();
        var branch = new Expander
        {
            Header = Label(text, current),
            Content = children,
            IsExpanded = true,
            Style = (Style)FindResource("Branch")
        };
        container.Children.Add(branch);
        return children;
    }

    internal static async Task OpenAsync(DependencyObject source, ProcessLiveEntry entry,
        DateTimeOffset? sampleTime = null, bool preferOriginal = false, ProcessFamily? family = null)
    {
        if (Window.GetWindow(source) is not { } owner) return;
        var profile = await Task.Run(() => ProcessProfile.Read(entry, family));
        if (!owner.IsVisible || !owner.IsEnabled || (owner as MainWindow ?? owner.Owner as MainWindow) is not { } main) return;
        var dialog = new ProcessPropertiesWindow(owner, entry, profile, sampleTime, preferOriginal, family,
            main.Feed.Labels.For(entry, family?.SessionId));
        if (!profile.Live) dialog.Readings.CheckForExit();
        main.Feed.Readings = dialog.Readings;
        try { dialog.ShowDialog(); }
        finally { main.Feed.Readings = null; }
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}
