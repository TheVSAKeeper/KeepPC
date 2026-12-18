using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Services.Platform;

namespace KeepPC.Wpf.ViewModels;

public sealed record ReleaseNotes(string Version, string[] Changes);

public sealed partial class AboutViewModel(IShellLauncher launcher, IClipboardService clipboard, ISettingsStore settings) : ObservableObject
{
    private const string Project = "https://github.com/" + UpdatePreferences.Repository;
    private readonly Lazy<ReleaseNotes[]> _notes = new(ReadNotes);
    public string Version => $"KeepPC {typeof(App).Assembly.GetName().Version?.ToString(3)}";
    public string Framework => $"KeepShell {typeof(ThemeManager).Assembly.GetName().Version?.ToString(3)}";
    public string SystemInfo => $"{RuntimeInformation.OSDescription}  ·  {RuntimeInformation.OSArchitecture}";
    public string Runtime => $"{RuntimeInformation.FrameworkDescription}  ·  {Framework}";
    public IReadOnlyList<ReleaseNotes> Releases => _notes.Value;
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

    private static ReleaseNotes[] ReadNotes()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("KeepPC.Changelog")!;
        using var reader = new StreamReader(stream);
        var releases = new List<ReleaseNotes>();
        List<string> changes = [];
        string? version = null;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (version != null) releases.Add(new(version, changes.ToArray()));
                version = line[3..];
                changes.Clear();
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                changes.Add(line[2..].Replace("`", ""));
        }
        if (version != null) releases.Add(new(version, changes.ToArray()));
        return releases.ToArray();
    }
}
