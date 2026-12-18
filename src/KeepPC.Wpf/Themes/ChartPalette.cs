using System.Windows;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Themes;

internal static class ChartPalette
{
    internal const string Cpu = "Chart.Cpu";
    internal const string Memory = "Chart.Memory";
    internal const string Graphics = "Chart.Graphics";
    internal const string Disk = "Chart.Disk";
    internal const string Receive = "Chart.Receive";
    internal const string Send = "Chart.Send";

    internal static string For(ResourceKind kind) => kind switch
    {
        ResourceKind.Cpu => Cpu,
        ResourceKind.Memory => Memory,
        ResourceKind.Graphics => Graphics,
        ResourceKind.Disk => Disk,
        ResourceKind.Network => Receive,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static readonly (string Key, string Fallback)[] Brushes =
    [
        (Cpu, "State.InfoText"),
        (Memory, "Accent.Text"),
        (Graphics, "State.SuccessText"),
        (Disk, "State.WarningText"),
        (Receive, "State.ErrorText"),
        (Send, "State.InfoText"),
        ("Chart.Grid", "Border.Default"),
        ("Chart.Cursor", "Fg.Muted"),
    ];

    public static void Apply(object? _, ThemeDefinition _1)
    {
        var palette = ThemeManager.FindPaletteDictionary();
        if (palette == null) return;
        foreach (var (key, fallback) in Brushes)
            Application.Current.Resources[key] = palette[key] ?? palette[fallback];
    }
}
