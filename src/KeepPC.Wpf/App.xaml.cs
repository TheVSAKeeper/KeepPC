using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KeepPC.Monitor;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeManager.Register(ThemeManager.DefaultDark);
        ThemeManager.Apply(ThemeManager.DefaultDark.Key);
        if (e.Args is ["--gallery", var input, var output])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var history = JsonSerializer.Deserialize<HistoryReport>(File.ReadAllText(input),
                    new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!;
                Directory.CreateDirectory(output);
                var view = new MainWindow(preview: true);
                void Save(string name, int width, int height, double scale = 1)
                {
                    var panel = (FrameworkElement)view.Content;
                    panel.Measure(new Size(width, height));
                    panel.Arrange(new Rect(0, 0, width, height));
                    panel.UpdateLayout();
                    var frame = new RenderTargetBitmap((int)(width * scale), (int)(height * scale),
                        96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    frame.Render(panel);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(frame));
                    using var file = File.Create(Path.Combine(output, name + ".png"));
                    png.Save(file);
                }
                Save("waiting", 650, 780);
                view.Display(history);
                Save("overview", 650, 780);
                view.PreviewNetwork();
                Save("network", 530, 620, 1.25);
                view.ShowError("Нет связи со сборщиком. Повторное подключение…");
                Save("offline", 650, 780);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Shutdown(1);
            }
            return;
        }
        if (e.Args is ["--measure", var duration, var outputFile] &&
            int.TryParse(duration, out int seconds) && seconds > 0)
        {
            var window = new MainWindow(smoke: true);
            window.Show();
            _ = MeasureAsync(window, seconds, outputFile);
            return;
        }
        new MainWindow().Show();
    }

    private async Task MeasureAsync(MainWindow window, int seconds, string file)
    {
        var processes = Process.GetProcessesByName("Taskmgr").Append(Process.GetCurrentProcess()).ToArray();
        try
        {
            var start = Stopwatch.GetTimestamp();
            var cpu = processes.Select(p => p.TotalProcessorTime).ToArray();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            var results = processes.Select((p, index) =>
            {
                p.Refresh();
                return new
                {
                    p.ProcessName,
                    CpuPct = Math.Round((p.TotalProcessorTime - cpu[index]).TotalSeconds * 100 / elapsed / Environment.ProcessorCount, 3),
                    PrivateMb = Math.Round(p.PrivateMemorySize64 / 1048576d, 1),
                    WorkingSetMb = Math.Round(p.WorkingSet64 / 1048576d, 1)
                };
            });
            using var stream = new FileStream(file, FileMode.CreateNew);
            JsonSerializer.Serialize(stream, new { elapsed, window.LastSequence, results });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
            if (window.IsVisible) window.Close();
        }
    }
}
