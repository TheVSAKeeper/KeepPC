using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using KeepShell.Updates;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class AboutViewModel(IShellLauncher launcher, IClipboardService clipboard, ISettingsStore settings) : ObservableObject
{
    private const string Project = "https://github.com/" + UpdatePreferences.Repository;
    private readonly Lazy<IReadOnlyList<JournalRelease>> _notes = new(ReadNotes);
    public string Version => $"KeepPC {typeof(App).Assembly.GetName().Version?.ToString(3)}";
    public string Framework => $"KeepShell {typeof(ThemeManager).Assembly.GetName().Version?.ToString(3)}";
    public string SystemInfo => $"{RuntimeInformation.OSDescription}  ·  {RuntimeInformation.OSArchitecture}";
    public string Runtime => $"{RuntimeInformation.FrameworkDescription}  ·  {Framework}";
    public IReadOnlyList<JournalRelease> Releases => _notes.Value;
    [ObservableProperty] private string _feedback = "";
    internal Action? OpenFeatures { get; set; }

    [RelayCommand]
    private void ShowFeatures() => OpenFeatures?.Invoke();

    [RelayCommand]
    private void Open(string page)
    {
        string? path = page switch
        {
            "guide" => Project + "/blob/master/GUIDE.md",
            "releases" => UpdatePreferences.Releases,
            "issues" => Project + "/issues/new/choose",
            "license" => Project + "/blob/master/LICENSE",
            "source" => Project,
            "data" => Path.GetDirectoryName(settings.FilePath),
            _ => null
        };
        Feedback = path != null && launcher.Open(path) ? "" : "Не удалось открыть ссылку или папку.";
    }

    [RelayCommand]
    private void CopyVersions() =>
        Feedback = clipboard.TrySetText($"{Version}\n{SystemInfo}\n{Runtime}") ? "Версии скопированы" : "Буфер обмена занят. Повторите копирование.";

    internal static IReadOnlyList<JournalRelease> ReadNotes()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("KeepPC.Changelog")!;
        using var reader = new StreamReader(stream);
        return ReleaseChangelog.ReadJournal(reader.ReadToEnd().Replace("`", ""));
    }
}
