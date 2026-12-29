using CommunityToolkit.Mvvm.ComponentModel;
using MahApps.Metro.IconPacks;
using KeepPC.Wpf.Themes;

namespace KeepPC.Wpf.ViewModels;

public sealed class SensorTile : ObservableObject
{
    private readonly SensorRow[] _sensors;

    internal SensorTile(SensorRow[] sensors)
    {
        _sensors = sensors;
        Peak = sensors[0];
        Refresh();
    }

    public SensorRow Peak { get; private set => SetProperty(ref field, value); }

    internal void Refresh()
    {
        var hottest = _sensors[0];
        foreach (var row in _sensors)
            if (row.Number.HasValue && (!hottest.Number.HasValue || row.Number > hottest.Number)) hottest = row;
        Peak = hottest;
    }

    internal static (int Order, PackIconLucideKind Icon, string Brush) Style(string id) =>
        id.TrimStart('/').Split('/')[0] switch
        {
            "cpu" or "amdcpu" or "intelcpu" or "genericcpu" => (0, PackIconLucideKind.Cpu, ChartPalette.Cpu),
            "gpu" or "gpu-nvidia" or "gpu-amd" or "gpu-intel" => (1, PackIconLucideKind.Gpu, ChartPalette.Graphics),
            "memory" or "ram" or "vram" => (2, PackIconLucideKind.MemoryStick, ChartPalette.Memory),
            "lpc" or "motherboard" or "board" => (3, PackIconLucideKind.CircuitBoard, ChartPalette.Receive),
            "ssd" or "hdd" or "disk" or "nvme" => (4, PackIconLucideKind.HardDrive, ChartPalette.Disk),
            _ => (5, PackIconLucideKind.Thermometer, ChartPalette.Cpu)
        };
}
