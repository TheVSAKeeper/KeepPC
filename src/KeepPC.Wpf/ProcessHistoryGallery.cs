using System.Windows;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepPC.Wpf.Views;
using KeepShell.Automation;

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
            history.Append(new(point.CapturedAtUtc, point.Elapsed, point.Cpu, point.Memory,
                point.PhysicalDisks, entries, null, null));
        }
        var view = new ProcessHistoryViewModel((query, token) => Task.FromResult(history.ReadProcesses(query, token)!),
            name == "history-group" ? ProcessMetric.WorkingSet : ProcessMetric.Cpu,
            (_, row) => row.Pid == 48000 ? Purpose : null);
        await view.OpenAsync();
        if (name == "history-moment") view.PeakCommand.Execute(null);
        if (name == "history-group") view.Grouped = true;
        if (name == "history-moment") view.ChooseCharts(view.Measures);
        if (name == "history-group") view.ChooseCharts(view.Measures.Take(2));
        Window dialog;
        if (name == "history-family" && view.Rows.FirstOrDefault(r => r.Statistic.Pid == 48000) is { } row &&
            await view.InspectAsync(row) is { } sample)
        {
            var family = sample.Family;
            var profile = new ProcessProfile(null, null, null, family.Parents, family.Children, false);
            dialog = new ProcessPropertiesWindow(owner, sample.Entry, profile, sample.Time, true, family, Purpose);
        }
        else dialog = new ProcessHistoryWindow(owner, view);
        dialog.Width = Math.Min(dialog.Width, owner.Width);
        dialog.Height = Math.Min(dialog.Height, owner.Height);
        dialog.Show();
        try
        {
            await context.SettleAsync();
            return context.Save(dialog, name);
        }
        finally { dialog.Close(); }
    }
}
