using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using static KeepPC.Wpf.Views.MenuChoices;
using KeepPC.Wpf.ViewModels;
using KeepPC.Core;
using KeepPC.Windows;
using KeepShell.Bootstrap;
using KeepShell.ViewModels;

namespace KeepPC.Wpf.Views;

public partial class ProcessesView : UserControl, IView<ProcessesViewModel>
{
    public ProcessesView() => InitializeComponent();

    private Point _origin;
    private ProcessColumn? _drag;

    private void StartColumn(object sender, MouseButtonEventArgs args)
    {
        _origin = args.GetPosition(this);
        _drag = ((Button)sender).DataContext as ProcessColumn;
    }

    private void DragColumn(object sender, MouseEventArgs args)
    {
        if (sender is not Button button || args.LeftButton != MouseButtonState.Pressed ||
            _drag is not { } column || button.DataContext != column || !button.IsMouseCaptured ||
            Math.Abs(args.GetPosition(this).X - _origin.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        _drag = null;
        button.ReleaseMouseCapture();
        _moving = column;
        try { DragDrop.DoDragDrop(button, new DataObject("KeepPC.Column", column.Key), DragDropEffects.Move); }
        finally { _moving = null; }
    }

    private void DropColumn(object sender, DragEventArgs args)
    {
        if (_moving != null && sender is Grid { DataContext: ProcessColumn target } &&
            DataContext is ProcessesViewModel page) page.Move(_moving, target);
    }

    private ProcessColumn? _moving;

    private void ResizeColumn(object sender, DragDeltaEventArgs args)
    {
        if (sender is not Thumb thumb) return;
        int delta = (int)Math.Round(args.HorizontalChange);
        if (thumb.DataContext is ProcessColumn column) column.Width += delta;
        else if (DataContext is ProcessesViewModel page)
            page.NameWidth = Math.Max(100, (int)Math.Round(thumb.TranslatePoint(new Point(thumb.ActualWidth, 0), Headers).X) + delta);
    }

    private void ColumnKey(object sender, KeyEventArgs args)
    {
        if (sender is not Button { DataContext: ProcessColumn column } || DataContext is not ProcessesViewModel page ||
            args.Key is not (Key.Left or Key.Right)) return;
        int direction = args.Key == Key.Left ? -1 : 1;
        if (Keyboard.Modifiers == ModifierKeys.Shift) column.Width += direction * 8;
        else if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            int index = page.VisibleColumns.ToList().IndexOf(column) + direction;
            if (index >= 0 && index < page.VisibleColumns.Count) page.Move(column, page.VisibleColumns[index]);
        }
        else return;
        args.Handled = true;
    }

    private void ProcessKey(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None ||
            sender is not ListBox { SelectedItem: ProcessRow row, DataContext: ProcessesViewModel page } ||
            page.SampleFor(row) is not { } sample) return;
        args.Handled = true;
        _ = ProcessPropertiesWindow.OpenAsync(this, sample.Entry, sample.Time, sample.PreferOriginal);
    }

    private void SelectComparison(object sender, MouseButtonEventArgs args)
    {
        if (DataContext is not ProcessesViewModel page || sender is not Grid { DataContext: ProcessRow row }) return;
        if (args.ClickCount == 2 && Keyboard.Modifiers == ModifierKeys.None &&
            page.SampleFor(row) is { } sample)
        {
            args.Handled = true;
            _ = ProcessPropertiesWindow.OpenAsync(this, sample.Entry, sample.Time, sample.PreferOriginal);
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || row.Instance == null) return;
        args.Handled = true;
        page.MarkCommand.Execute(row);
    }

    private void OpenHistory(object sender, RoutedEventArgs args) => ProcessHistoryWindow.Open(this);

    private void OpenProcess(object sender, ContextMenuEventArgs args)
    {
        var target = (args.OriginalSource as FrameworkElement)?.DataContext as WindowTarget?;
        if (sender is not ListBoxItem { DataContext: ProcessRow row, ContextMenu: { } menu } ||
            !FillProcessMenu(menu, row, target))
            args.Handled = true;
    }

    internal bool FillProcessMenu(ContextMenu menu, ProcessRow row, WindowTarget? target = null)
    {
        menu.Items.Clear();
        if (DataContext is not ProcessesViewModel page || page.SampleFor(row) is not { } sample) return false;
        var properties = new MenuItem { Header = "Свойства…", InputGestureText = "Enter" };
        properties.Click += (_, _) => _ = ProcessPropertiesWindow.OpenAsync(this, sample.Entry, sample.Time, sample.PreferOriginal);
        menu.Items.Add(properties);
        if (row.Instance == null) return true;
        var history = new MenuItem { Header = "История запуска…" };
        history.Click += (_, _) => ProcessHistoryWindow.Open(this, row.Instance);
        menu.Items.Add(history);
        menu.Items.Add(new MenuItem
        {
            Header = row.Pinned ? "Открепить" : "Закрепить",
            Command = page.PinCommand,
            CommandParameter = row
        });
        menu.Items.Add(new MenuItem
        {
            Header = row.Compared ? "Убрать из сравнения" : "Добавить к сравнению",
            Command = page.MarkCommand,
            CommandParameter = row
        });
        if (sample.Entry.Pid > 4 && sample.Entry.StartedAtUtc.HasValue)
        {
            var role = new MenuItem { Header = "Роль в сети", ToolTip = "Выбор сохранится для всех запусков этого файла." };
            FillRoleChoices(role.Items, sample.Entry);
            menu.Items.Add(role);
        }
        var windows = page.WindowsFor(row);
        if (target is { } selected)
            windows = windows.Contains(selected) ? [selected] : [];
        if (windows.Count > 0)
        {
            menu.Items.Add(new Separator());
            AddAction("Выделить окно", "Мигнуть заголовком и кнопкой на панели задач", maximize: false);
            AddAction("Развернуть и вывести на передний план", "Развернуть окно и переключиться на него", maximize: true);
        }
        if (!row.CanClose) return true;
        menu.Items.Add(new Separator());
        var close = new MenuItem { Header = "Закрыть главное окно…", ToolTip = "Как нажатие крестика в главном окне приложения" };
        close.Click += (_, _) => RequestClose(row);
        menu.Items.Add(close);
        return true;

        void AddAction(string title, string hint, bool maximize)
        {
            var action = new MenuItem { Header = title, ToolTip = hint };
            menu.Items.Add(action);
            foreach (var window in windows)
            {
                var choice = action;
                if (windows.Count > 1)
                {
                    string label = $"{action.Items.Count + 1}. {window.Title}";
                    var caption = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 };
                    choice = new MenuItem { Header = caption, ToolTip = window.Title };
                    System.Windows.Automation.AutomationProperties.SetName(choice, label);
                    action.Items.Add(choice);
                }
                choice.Click += (_, _) =>
                {
                    if (page.ActivateWindow(sample.Entry, window, maximize) is { } error &&
                        Window.GetWindow(this)?.DataContext is MonitorShellViewModel shell)
                        shell.Toasts.Show(error, StatusSeverity.Error);
                };
            }
        }
    }

    internal void FillRoleChoices(ItemCollection choices, ProcessLiveEntry entry)
    {
        var current = entry.Traffic?.Role is NetworkRole.ManualRelay or NetworkRole.ManualApplication
            ? entry.Traffic.Role : NetworkRole.None;
        void Option(string title, NetworkRole role) => choices.Add(Choice(title, current == role, selected =>
        {
            if (selected && role != current) _ = SaveRoleAsync(entry, role);
        }));
        Option("Определять автоматически", NetworkRole.None);
        Option("Посредник", NetworkRole.ManualRelay);
        Option("Приложение", NetworkRole.ManualApplication);
    }

    private async Task SaveRoleAsync(ProcessLiveEntry entry, NetworkRole role)
    {
        if (entry.StartedAtUtc is not { } started || Window.GetWindow(this)?.DataContext is not MonitorShellViewModel shell) return;
        try
        {
            await Task.Run(() => NetworkRules.Set(entry.Pid, started, role));
            shell.Toasts.Show($"Роль {entry.Name} сохранена. Изменение появится в следующем замере.");
        }
        catch (InvalidOperationException ex) { shell.Toasts.Show(ex.Message, StatusSeverity.Error); }
    }

    private void RequestClose(ProcessRow row)
    {
        var owner = Window.GetWindow(this);
        if (owner == null || !row.CanClose || !int.TryParse(row.Pid, out int pid) || pid == Environment.ProcessId) return;
        if (MessageBox.Show(owner, $"Закрыть главное окно {row.Name} (PID {pid})? Сохраните работу. Дескрипторы освободятся при выходе процесса. Приложение может остаться в фоне.",
            "Закрытие окна", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            _ = process.SafeHandle;
            if (process.StartTime.ToUniversalTime() == row.StartedAtUtc?.UtcDateTime &&
                !process.HasExited && process.CloseMainWindow()) return;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        MessageBox.Show(owner, "Окно недоступно или процесс сменился. Обновите список.", "KeepPC");
    }

    private void OpenColumns(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ProcessesViewModel page || sender is not ContextMenu menu) return;
        menu.Items.Clear();
        if (Window.GetWindow(this)?.DataContext is MonitorShellViewModel shell)
        {
            menu.Items.Add(Choice("Компактный список", shell.Preferences.CompactProcesses, value => shell.Preferences.CompactProcesses = value));
            menu.Items.Add(new Separator());
        }
        foreach (var column in page.Columns)
        {
            var item = Choice(column.Title, column.Visible, value => column.Visible = value);
            item.ToolTip = column.Hint;
            item.StaysOpenOnClick = true;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var units = new MenuItem { Header = "Значения ресурсов" };
        foreach (var column in page.Columns.Where(c => c.SupportsPercent))
        {
            var resource = new MenuItem { Header = column.Title };
            resource.Items.Add(Choice("Проценты", column.Percent, _ => column.Percent = true));
            resource.Items.Add(Choice("Значения", !column.Percent, _ => column.Percent = false));
            units.Items.Add(resource);
        }
        menu.Items.Add(units);
        var reset = new MenuItem { Header = "Сбросить столбцы" };
        reset.Click += (_, _) => page.ResetColumns();
        menu.Items.Add(reset);
    }
}
