using System.Windows;
using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepPC.Wpf.Views;
using KeepShell.Automation;
using KeepShell.Services.Platform;

namespace KeepPC.Wpf;

internal static class ProcessHistoryGallery
{
    internal static readonly string? Purpose = LaunchPurpose.Read("dotnet", @"dotnet build C:\Demo\KeepPC.csproj");

    internal static ProcessLiveEntry[] Origins(ProcessLiveEntry[] entries, DateTimeOffset now) =>
    [
        new(48000, 501, "dotnet", "PowerShell", true, 14.2, 250, 192, 221, 12, 0, 0, 0, 0)
        { StartedAtUtc = now.AddMinutes(-1), HasCpuRate = true },
        .. entries.Select(p => p with { ParentName = "Explorer", ParentPid = 500, ParentAlive = true })
    ];

    internal static async Task<GalleryShot> CaptureAsync(Window owner, GalleryContext context, string name, HistoryReport input)
    {
        var history = new SampleHistory(input.Period, null, TimeProvider.System);
        var points = input.Samples.TakeLast(60).ToArray();
        var archiveEntries = new List<ArchiveEntry>();
        var start = points[0].CapturedAtUtc;
        for (int i = 0; i < points.Length; i++)
        {
            var point = points[i];
            var entries = point.TopMemory.Concat(point.TopCpu).Concat(point.TopIo).DistinctBy(row => row.Pid).ToList();
            if (i < points.Length * 0.8 && entries.All(row => row.Pid != 48000))
            {
                if (i < points.Length * 0.4)
                {
                    if (entries.All(row => row.Pid != 500))
                        entries.Add(new ProcessLiveEntry(500, 0, "Explorer", "", true, 0, 50, 20, 12, 5, 0, 0, 0, 0)
                        { StartedAtUtc = start.AddHours(-2), HasCpuRate = true });
                    if (entries.All(row => row.Pid != 501))
                        entries.Add(new ProcessLiveEntry(501, 500, "PowerShell", "Explorer", true, 0, 25, 30, 11, 3, 0, 0, 0, 0)
                        { StartedAtUtc = start.AddMinutes(-2), HasCpuRate = true });
                }
                double load = i == points.Length / 2 ? 86 : 11 + 6 * Math.Sin(i * 0.4) + i % 4;
                bool parent = i < points.Length * 0.4;
                entries.Add(new ProcessLiveEntry(48000, 501, "dotnet", parent ? "PowerShell" : "", parent, load, 250, 192, 221, 12, 0, 0, 0, 0)
                {
                    StartedAtUtc = start.AddSeconds(-1),
                    HasCpuRate = i > 0,
                    NetworkBitsPerSec = 0
                });
            }
            archiveEntries.Add(history.Append(new(point.CapturedAtUtc, point.Elapsed, point.Cpu, point.Memory,
                point.PhysicalDisks, entries, null, null)));
        }
        var view = new ProcessHistoryViewModel((query, token) => Task.FromResult(history.ReadProcesses(query, token)!),
            name == "history-group" ? ProcessMetric.WorkingSet : ProcessMetric.Cpu,
            (_, row) => row.Pid == 48000 ? Purpose : null)
        {
            Usage = new((period, _, _) => Task.FromResult(UsageExample(period, start))),
            Archive = name == "history-archive" ? await ArchiveAsync(archiveEntries) : null
        };
        await view.OpenAsync();
        if (name == "history-archive") view.Mode = 3;
        if (name is "history-usage" or "history-clear") view.Mode = 2;
        if (name == "history-moment") view.PeakCommand.Execute(null);
        if (name == "history-group") view.Grouped = true;
        var shell = (MonitorShellViewModel)owner.DataContext;
        shell.History.Show(view);
        shell.NavigateByKey("history");
        await context.SettleAsync();
        var window = (ProcessHistoryView)(ViewCapture.Find(owner, "HistoryPage") ?? throw new InvalidOperationException("HistoryPage"));
        if (name == "history-clear") Click(window.UsagePage.ClearButton);
        Window dialog = owner;
        if (name == "history-family" && view.Rows.FirstOrDefault(r => r.Statistic.Pid == 48000) is { } row &&
            await view.InspectAsync(row) is { } sample)
        {
            var family = sample.Family;
            var profile = new ProcessProfile(null, null, null, family.Parents, family.Children, false);
            dialog = new ProcessPropertiesWindow(owner, sample.Entry, profile, sample.Time, true, family, Purpose);
            dialog.Width = Math.Min(dialog.Width, owner.Width);
            dialog.Height = Math.Min(dialog.Height, owner.Height);
            dialog.Show();
        }
        try
        {
            if (name is "history-moment" or "history-group" or "history-picker")
            {
                Click(window.ChartPicker);
                Click(window.AllCharts);
                if (view.Charts.Length != view.Measures.Count) throw new InvalidOperationException("Не показаны все графики.");
                if (name != "history-moment")
                {
                    Click(window.ClearSelection);
                    if (view.Charts.Length != 0) throw new InvalidOperationException("Не снят выбор графиков.");
                    foreach (var choice in window.Choices.Children.OfType<CheckBox>().Take(2))
                    {
                        choice.IsChecked = true;
                        Click(choice);
                    }
                }
                if (view.Charts.Length != (name == "history-moment" ? view.Measures.Count : 2))
                    throw new InvalidOperationException("Графики не обновились при выборе.");
                if (name != "history-picker")
                {
                    window.FitToPeak.IsChecked = name == "history-group";
                    Click(window.FitToPeak);
                    if (view.FitToPeak != window.FitToPeak.IsChecked) throw new InvalidOperationException("Не изменена шкала.");
                    Click(window.HidePicker);
                    window.TwoColumns.IsChecked = name == "history-moment";
                    if (name == "history-moment")
                    {
                        window.UpdateLayout();
                        var splitter = window.ChartSplitter;
                        var top = window.HistoryContent.RowDefinitions[0];
                        double before = top.ActualHeight;
                        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                        splitter.RaiseEvent(new DragDeltaEventArgs(0, 32) { RoutedEvent = Thumb.DragDeltaEvent });
                        splitter.RaiseEvent(new DragCompletedEventArgs(0, 32, false) { RoutedEvent = Thumb.DragCompletedEvent });
                        window.UpdateLayout();
                        if (top.ActualHeight <= before) throw new InvalidOperationException("Высота графиков не изменилась.");
                        window.ChartHeight.Value = 94;
                    }
                }
            }
            await context.SettleAsync();
            return context.Save(dialog, name);
        }
        finally
        {
            if (dialog != owner) dialog.Close();
            if (name == "history-clear") Click(window.UsagePage.CancelButton);
        }
    }

    private static async Task<ArchiveViewModel> ArchiveAsync(List<ArchiveEntry> entries)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var archive = new HistoryArchive(directory.FullName);
            await Task.Run(() =>
            {
                var start = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(12));
                var session = Guid.NewGuid();
                for (int i = 0; i < 30; i++)
                {
                    var minute = entries.Select((entry, j) => entry with
                    {
                        Point = entry.Point with
                        {
                            CapturedAtUtc = start.AddMinutes(i).AddSeconds(j).ToUniversalTime(),
                            Sequence = i * entries.Count + j + 1,
                            Cpu = entry.Point.Cpu with { ProcessorTimePct = i == 29 && j == entries.Count / 2 ? 98 : 21 + i % 8 * 4 + 8 * Math.Sin(j * 0.6) }
                        }
                    }).ToList();
                    archive.Save(session, minute);
                }
            });
            var view = new ArchiveViewModel(archive, true);
            await view.LoadAsync();
            if (view.Rows.Length == 0 || view.Minutes.Length != 30 || view.Cursor != entries.Count / 2)
                throw new InvalidOperationException("Не открылась минута с пиком нагрузки.");
            return view;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static UsageReport UsageExample(UsagePeriod period, DateTimeOffset start)
    {
        var names = new[] { "Редактор", "Браузер", "KeepPC", "Терминал", "Studio", "Preview", "Explorer", "Почта" };
        var rows = names.Select((name, i) => new UsageRow(name, name, TimeSpan.FromMinutes(90 - i * 10),
            TimeSpan.FromMinutes(24 - i * 3), TimeSpan.FromMinutes(61 - i * 7), i + 1,
            [
                new(start, start.AddSeconds(12), UsageState.Background, 48000, start, 12),
                new(start.AddSeconds(12), start.AddSeconds(48), UsageState.Foreground, 48000, start, 48),
                new(start.AddSeconds(48), start.AddMinutes(1), UsageState.Closed, 0, default, 60)
            ])).ToArray();
        return new(period, Guid.Empty, start.AddHours(-2), start.AddMinutes(1), TimeSpan.FromMinutes(121), TimeSpan.FromMinutes(116), rows);
    }

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
}
