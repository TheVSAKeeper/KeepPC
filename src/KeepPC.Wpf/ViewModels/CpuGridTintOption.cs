using CommunityToolkit.Mvvm.ComponentModel;
using KeepPC.Core;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class CpuGridTintOption(CpuGridTintMode mode, string title) : ObservableObject
{
    public const string Hint = "Цвет сетки различает объёмы L3, типы ядер или группы общего L3. Автовыбор проверяет их по порядку.";

    public CpuGridTintMode Mode { get; } = mode;
    public string Title { get; } = title;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    private string? _unavailableReason;
    public bool IsAvailable => UnavailableReason == null;

    internal static CpuGridTintOption[] Create() =>
    [
        new(CpuGridTintMode.Auto, "Автоматически"),
        new(CpuGridTintMode.ByL3Size, "По объёму L3"),
        new(CpuGridTintMode.ByCoreType, "По типу ядра"),
        new(CpuGridTintMode.ByL3Group, "По группам L3"),
        new(CpuGridTintMode.None, "Выключено")
    ];

    internal static string? Reason(IEnumerable<CoreAffinity?> cores, CpuGridTintMode mode)
    {
        if (mode is CpuGridTintMode.Auto or CpuGridTintMode.None) return null;
        long? first = null;
        foreach (var core in cores)
        {
            long? key = mode switch
            {
                CpuGridTintMode.ByL3Size => core?.L3Bytes,
                CpuGridTintMode.ByCoreType => core?.EfficiencyClass,
                CpuGridTintMode.ByL3Group => core?.L3Group,
                _ => null
            };
            if (key == null) continue;
            if (first.HasValue && first != key) return null;
            first = key;
        }
        return mode switch
        {
            CpuGridTintMode.ByL3Size => first.HasValue ? "Известен только один объём L3." : "Нет данных об объёме L3 по ядрам.",
            CpuGridTintMode.ByCoreType => first.HasValue ? "Известен только один класс ядра." : "Нет данных о классах ядер.",
            _ => first.HasValue ? "Известна только одна группа L3." : "Нет данных о группах L3."
        };
    }
}
