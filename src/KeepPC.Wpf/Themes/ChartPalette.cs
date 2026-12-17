using System.Windows;
using KeepShell.Bootstrap;

namespace KeepPC.Wpf.Themes;

internal static class ChartPalette
{
    private static readonly (string Key, string Fallback)[] Brushes =
    [
        ("Chart.Cpu", "State.InfoText"),
        ("Chart.Memory", "Accent.Text"),
        ("Chart.Graphics", "State.SuccessText"),
        ("Chart.Disk", "State.WarningText"),
        ("Chart.Receive", "State.ErrorText"),
        ("Chart.Send", "State.InfoText"),
        ("Chart.Grid", "Border.Default"),
        ("Chart.Cursor", "Fg.Muted"),
    ];

    public static void Apply(object? sender, ThemeDefinition theme)
    {
        var palette = ThemeManager.FindPaletteDictionary();
        if (palette == null) return;
        foreach (var (key, fallback) in Brushes)
            Application.Current.Resources[key] = palette[key] ?? palette[fallback];
    }
}
