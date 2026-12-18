using System.Globalization;
using KeepPC.Core;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using KeepPC.Wpf.Views;
using KeepShell.Testing;
using KeepShell.ViewModels;

namespace KeepPC.Tests;

public sealed class CpuGridPreferencesTests
{
    [Test]
    [Arguments(0, CpuGridTintStrength.Weak)]
    [Arguments(1, CpuGridTintStrength.Moderate)]
    [Arguments(2, CpuGridTintStrength.Strong)]
    public async Task SavedIntensityKeepsOriginalMeaning(int saved, CpuGridTintStrength strength)
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        ((KeepShell.Bootstrap.ISettingsStore)store).SetInt("wpf.monitor.cpuGridTintStrength", saved);
        using var themes = new ThemeSelectionViewModel(store);
        var preferences = new PreferencesViewModel(store, themes);
        await Assert.That(preferences.CpuGridTintStrength).IsEqualTo(strength);
    }

    [Test]
    public async Task PersistsTintAndRestoresMonitorDefaults()
    {
        PackScheme.Ensure();
        var store = new MemorySettings();
        using var themes = new ThemeSelectionViewModel(store);
        var preferences = new PreferencesViewModel(store, themes);
        await Assert.That(preferences.CpuGridTintMode).IsEqualTo(CpuGridTintMode.Auto);
        await Assert.That(preferences.CpuGridTintStrength).IsEqualTo(CpuGridTintStrength.Weak);
        preferences.CpuGridTintMode = CpuGridTintMode.ByL3Group;
        preferences.CpuGridTintStrength = CpuGridTintStrength.Strong;
        var reopened = new PreferencesViewModel(store, themes);
        await Assert.That(reopened.CpuGridTintMode).IsEqualTo(CpuGridTintMode.ByL3Group);
        await Assert.That(reopened.CpuGridTintStrength).IsEqualTo(CpuGridTintStrength.Strong);
        reopened.ResetSectionCommand.Execute("monitor");
        var reset = new PreferencesViewModel(store, themes);
        await Assert.That(reset.CpuGridTintMode).IsEqualTo(CpuGridTintMode.Auto);
        await Assert.That(reset.CpuGridTintStrength).IsEqualTo(CpuGridTintStrength.Weak);
    }

    [Test]
    [Arguments(CpuGridTintMode.ByL3Size, true)]
    [Arguments(CpuGridTintMode.ByCoreType, false)]
    [Arguments(CpuGridTintMode.ByL3Group, true)]
    [Arguments(CpuGridTintMode.Auto, true)]
    [Arguments(CpuGridTintMode.None, true)]
    public async Task AvailabilityAndGraphBindingUseOnlyObservedDifferences(CpuGridTintMode mode, bool available)
    {
        CoreAffinity[] cores =
        [
            new(0, 1, 0, 32L << 20, false) { EfficiencyClass = 0, L3Group = 0 },
            new(0, 2, 1, 96L << 20, true) { L3Group = 1 },
            new(0, 4, 2, null, false)
        ];
        var chart = new ChartSeries("Chart.Cpu", [10], [], 100, -1)
        {
            Processors = cores.Select((core, number) => new ProcessorSeries(0, number, [10]) { Affinity = core }).ToArray()
        };
        var reason = CpuGridTintOption.Reason(cores, mode);
        var effective = (CpuGridTintMode)new CpuGridTintModeConverter().Convert([mode, chart], typeof(CpuGridTintMode),
            null!, CultureInfo.InvariantCulture);
        await Assert.That(reason == null).IsEqualTo(available);
        await Assert.That(effective).IsEqualTo(available ? mode : CpuGridTintMode.None);
    }
}
