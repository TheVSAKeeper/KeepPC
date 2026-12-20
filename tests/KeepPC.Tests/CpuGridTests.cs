using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Tests;

public sealed class CpuGridTests
{
    [Test]
    [Arguments(46.5)]
    [Arguments(93.75)]
    [Arguments(500)]
    public async Task HourGridKeepsBothExtremesAtOriginalIndices(double width)
    {
        var values = Enumerable.Range(0, 3600).Select(i => (double?)(40 + i % 7)).ToArray();
        values[1500] = 100;
        values[1501] = 0;
        values[2080] = 1;
        values[2081] = 99;
        var expected = Enumerable.Range(0, values.Length)
            .GroupBy(i => Math.Min((int)Math.Ceiling(width) - 1, (int)(i * width / (values.Length - 1))))
            .SelectMany(group => new[] { group.MinBy(i => values[i]), group.MaxBy(i => values[i]) })
            .Append(0).Append(values.Length - 1).Distinct().Order();
        var drawn = TraceGraph.PixelExtrema(values, 0, width, null);
        await Assert.That(drawn.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    [Arguments(1)]
    [Arguments(9.25)]
    [Arguments(51)]
    public async Task CachedExtremesMatchEveryPointAcrossSlidingPagesAndHoles(double width)
    {
        var points = ShellTests.Report(Guid.NewGuid(), Enumerable.Range(1, 4200).ToArray()).Samples.ToArray();
        static double? Read(KeepPC.Monitor.HistoryPoint p) => p.Sequence switch
        {
            515 or 1073 => null,
            63 or 2048 => 100,
            64 or 2049 => 0,
            _ => 40 + p.Sequence % 7
        };
        var previous = ChartValues.Project(points[..3600], Read, null);
        var moved = ChartValues.Project(points[37..], Read, previous);
        foreach (var values in new[] { previous, moved })
        {
            var raw = values.ToArray();
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == null || i > 0 && raw[i - 1] != null) continue;
                var expected = TraceGraph.PixelExtrema(raw, i, width, null);
                var actual = TraceGraph.PixelExtrema(values, i, width, null);
                await Assert.That(actual.SequenceEqual(expected)).IsTrue();
            }
            var first = TraceGraph.PixelExtrema(values, 0, width, i => i == 150);
            await Assert.That(first.Last()).IsEqualTo(149);
        }
    }

    [Test]
    public async Task DenseGridStopsAtMissingSamplesAndCollectorBoundariesInsideOnePixel()
    {
        double?[] values = [20, 20, 20, null, 90, 10, 70, 50, 50, 50];
        int[] Run(int start) => TraceGraph.PixelExtrema(values, start, 1, i => i is 5 or 7).ToArray();
        await Assert.That(Run(0).SequenceEqual([0, 2])).IsTrue();
        await Assert.That(Run(4).SequenceEqual([4])).IsTrue();
        await Assert.That(Run(5).SequenceEqual([5, 6])).IsTrue();
        await Assert.That(Run(7).SequenceEqual([7, 9])).IsTrue();
    }

    [Test]
    [Arguments(32, 1, 0, CpuGridTintMode.ByL3Size)]
    [Arguments(96, 1, 0, CpuGridTintMode.ByCoreType)]
    [Arguments(96, 0, 1, CpuGridTintMode.ByL3Group)]
    [Arguments(96, 0, 0, CpuGridTintMode.None)]
    [Arguments(null, null, null, CpuGridTintMode.None)]
    public async Task AutoRequiresTwoDifferentKnownKeys(int? size, int? coreType, int? l3Group, CpuGridTintMode expected)
    {
        ProcessorSeries[] lines = [Line(0, 0, 96, 0, 0), Line(1, 1, size, coreType, l3Group), new(0, 2, [])];
        await Assert.That(CpuGrid.Resolve(lines, CpuGridTintMode.Auto)).IsEqualTo(expected);
    }

    [Test]
    public async Task HoverUsesPhysicalCoreOrSharedL3AcrossWindowsGroups()
    {
        var source = Line(0, 0, 96, 0, 0);
        var sibling = Line(1, 0, 96, 0, 0);
        var shared = Line(0, 1, 96, 0, 0) with { Group = 1 };
        var sameSize = Line(1, 2, 96, 0, 1);
        var unknown = Line(2, 3, 96, null, null);
        await Assert.That(CpuGrid.Related(source, sibling, false)).IsTrue();
        await Assert.That(CpuGrid.Related(source, shared, false)).IsFalse();
        await Assert.That(CpuGrid.Related(source, shared, true)).IsTrue();
        await Assert.That(CpuGrid.Related(source, sameSize, true)).IsFalse();
        await Assert.That(CpuGrid.Related(source, unknown, true)).IsFalse();
        await Assert.That(CpuGrid.Related(unknown, unknown, true)).IsFalse();
    }

    [Test]
    [Arguments(false, 600, 240)]
    [Arguments(true, 360, 165)]
    public async Task RenderKeepsThreadHitMappingAndTooltipInBothPalettes(bool light, int width, int height)
    {
        var completion = new TaskCompletionSource<(int Hit, string Tooltip, bool Hover, bool Weak, bool Strong)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Render(light, width, height)); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var result = await completion.Task;
        await Assert.That(result.Hit).IsEqualTo(2);
        await Assert.That(result.Tooltip).Contains("ЦП 2").And.Contains("L3 96").And.Contains("3D V-Cache");
        await Assert.That(result.Hover).IsTrue();
        await Assert.That(result.Weak).IsTrue();
        await Assert.That(result.Strong).IsTrue();
    }

    private static (int Hit, string Tooltip, bool Hover, bool Weak, bool Strong) Render(bool light, int width, int height)
    {
        var foreground = light ? Brushes.RoyalBlue : Brushes.LightSkyBlue;
        var grid = light ? new SolidColorBrush(Color.FromRgb(218, 223, 229)) : new SolidColorBrush(Color.FromRgb(41, 52, 68));
        var graph = new TraceGraph
        {
            Detail = true,
            Resources =
            {
                ["Chart.Grid"] = grid, ["Chart.Cpu"] = foreground, ["Chart.Graphics"] = Brushes.MediumTurquoise,
                ["Chart.Disk"] = Brushes.YellowGreen, ["Accent.Text"] = light ? Brushes.DarkMagenta : Brushes.Plum,
                ["Chart.Memory"] = Brushes.Plum, ["Chart.Receive"] = Brushes.Salmon,
                ["Fg.Primary"] = light ? Brushes.Black : Brushes.White,
                ["Fg.Secondary"] = light ? Brushes.DimGray : Brushes.LightGray
            },
            Series = new("Chart.Cpu", [10, 30, 20, 50, 25], [], 100, -1)
            {
                Processors = [Line(0, 0, 96, 0, 0), Line(1, 1, 32, 1, 1),
                    Line(2, 0, 96, 0, 0), Line(3, 1, 32, 1, 1)]
            }
        };
        var root = new Border { Background = light ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(20, 27, 38)), Child = graph };
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        var hit = new Point(width * 0.79, height * 0.3);
        int processor = graph.Hit(hit, 4).Processor;
        byte[] weak = Capture("weak");
        var tip = graph.ShowReading(hit);
        var content = (CpuReadingTip)tip!.Content;
        var heading = (DockPanel)content.Children[0];
        string tooltip = string.Join(" ", heading.Children.OfType<TextBlock>().Select(text => text.Text))
            + " " + ((TextBlock)content.Children[1]).Text;
        byte[] hover = Capture("hover");
        graph.CloseReading();
        graph.CpuGridTintMode = CpuGridTintMode.ByL3Group;
        byte[] group = Capture("group");
        graph.CpuGridTintMode = CpuGridTintMode.ByCoreType;
        byte[] type = Capture("type");
        if (group.AsSpan().SequenceEqual(type) || group.AsSpan().SequenceEqual(weak) || type.AsSpan().SequenceEqual(weak))
            throw new InvalidOperationException("При совпадении групп смешаны палитры сетки.");
        graph.CpuGridTintMode = CpuGridTintMode.ByL3Size;
        graph.CpuGridTintStrength = CpuGridTintStrength.Strong;
        byte[] strong = Capture("strong");
        graph.CpuGridTintMode = CpuGridTintMode.None;
        byte[] off = Capture("off");
        grid.Color = Colors.Tomato;
        var recolored = Capture("recolored");
        if (off.AsSpan().SequenceEqual(recolored))
            throw new InvalidOperationException("Сетка не отразила изменение цвета без нового замера.");
        var refreshed = graph.Series! with { Values = [10, 30, 20, 50, 26] };
        graph.Series = refreshed;
        graph.Resources["Chart.Cpu"] = Brushes.Gold;
        var themed = Capture("themed");
        graph.Series = refreshed with { BrushKey = "Chart.Memory" };
        if (recolored.AsSpan().SequenceEqual(themed) || themed.AsSpan().SequenceEqual(Capture("switched")))
            throw new InvalidOperationException("График не отразил смену темы или показателя.");
        return (processor, tooltip, !weak.AsSpan().SequenceEqual(hover), !weak.AsSpan().SequenceEqual(off),
            !strong.AsSpan().SequenceEqual(weak));

        byte[] Capture(string mode)
        {
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            if (Environment.GetEnvironmentVariable("KEEPPC_CPU_GRID_CAPTURE") is { Length: > 0 } path)
            {
                Directory.CreateDirectory(path);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(path, $"cpu-grid-{(light ? "light" : "dark")}-{mode}.png"));
                png.Save(output);
            }
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }
    }

    private static ProcessorSeries Line(int number, int core, int? size, int? coreType, int? l3Group) =>
        new(0, number, [12 + number * 4, 38 + number * 3, 21, 64 - number * 4, 45])
        {
            Affinity = new(0, 1UL << number, core, size * (1L << 20), size == 96)
            {
                EfficiencyClass = (byte?)coreType,
                L3Group = l3Group
            }
        };
}
