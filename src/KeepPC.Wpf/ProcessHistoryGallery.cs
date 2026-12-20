using System.Windows;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using KeepPC.Wpf.Views;
using KeepShell.Automation;

namespace KeepPC.Wpf;

internal static class ProcessHistoryGallery
{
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
                double load = i == points.Length / 2 ? 86 : 11 + 6 * Math.Sin(i * 0.4) + i % 4;
                entries.Add(new ProcessLiveEntry(48000, 501, "dotnet", "PowerShell", true, load, 250, 192, 221, 12, 0, 0, 0, 0)
                {
                    StartedAtUtc = start.AddSeconds(-1), HasCpuRate = i > 0, NetworkBitsPerSec = 0
                });
            }
            history.Append(new(point.CapturedAtUtc, point.Elapsed, point.Cpu, point.Memory,
                point.PhysicalDisks, entries, null, null));
        }
        var view = new ProcessHistoryViewModel((query, token) => Task.FromResult(history.ReadProcesses(query, token)!),
            name == "history-group" ? ProcessMetric.WorkingSet : ProcessMetric.Cpu);
        await view.OpenAsync();
        if (name == "history-moment") view.PeakCommand.Execute(null);
        if (name == "history-group") view.Grouped = true;
        var dialog = new ProcessHistoryWindow(owner, view);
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
