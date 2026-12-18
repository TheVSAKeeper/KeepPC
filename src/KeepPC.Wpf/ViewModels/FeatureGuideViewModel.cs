using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Updates;
using KeepShell.Services.Platform;

namespace KeepPC.Wpf.ViewModels;

public sealed record FeatureGuideResults(string Title, FeatureGuideCard[] Cards);
public sealed record FeatureGuideReleaseFilter(string Kind, string Label, string ShortLabel);

public sealed partial class FeatureGuideViewModel : ObservableObject
{
    private readonly IClipboardService _clipboard;
    private readonly Func<FeatureGuideTarget, bool> _navigate;
    private readonly Func<string?> _findCli;
    private FeatureCatalog? _catalog;
    private int _suggestionIndex;

    public FeatureGuideViewModel(IClipboardService clipboard, Func<FeatureGuideTarget, bool> navigate)
        : this(clipboard, navigate, () => Environment.ProcessPath is { } desktop ? ProductInstallation.FromDesktop(desktop).Cli : null)
    {
    }

    internal FeatureGuideViewModel(IClipboardService clipboard, Func<FeatureGuideTarget, bool> navigate, Func<string?> findCli)
    {
        _clipboard = clipboard;
        _navigate = navigate;
        _findCli = findCli;
    }

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial FeatureGuideCategory? SelectedCategory { get; set; }
    [ObservableProperty] public partial FeatureGuideReleaseFilter? SelectedRelease { get; set; }
    [ObservableProperty] public partial string Feedback { get; private set; } = "";
    [ObservableProperty] public partial FeatureGuideResults[] Results { get; private set; } = [];

    public IReadOnlyList<FeatureGuideCategory> Categories => _catalog?.Categories ?? [];
    public IReadOnlyList<FeatureGuideReleaseFilter> ReleaseFilters { get; private set; } = [];
    public bool HasFeedback => Feedback.Length != 0;
    public bool ShowSuggestions => _catalog != null && !HasFilters;
    public FeatureGuideCard? Suggestion => _catalog?.Suggestions[_suggestionIndex];
    public string SuggestionPosition => _catalog == null ? "" : $"{_suggestionIndex + 1} из {_catalog.Suggestions.Length}";
    public bool HasFilters => SelectedCategory != null || !ShowCategories || SelectedRelease?.Kind.Length > 0;
    public bool ShowCategories => string.IsNullOrWhiteSpace(Query);
    public bool HasNoResults => _catalog != null && HasFilters && Results.Length == 0;
    public int ResultCount => Results.Sum(group => group.Cards.Length);
    public string SearchStatus => ShowCategories ? $"Найдено: {ResultCount}" : $"Найдено во всех категориях: {ResultCount}";

    internal void Open()
    {
        if (_catalog != null) return;
        _catalog = FeatureCatalog.Load();
        ReleaseFilters =
        [
            new("", "Все выпуски", "Все"),
            new("new", $"Новое в {_catalog.LatestRelease}", "Новое"),
            new("updated", $"Обновлено в {_catalog.LatestRelease}", "Обновлено")
        ];
        OnPropertyChanged(nameof(Categories));
        OnPropertyChanged(nameof(ReleaseFilters));
        SelectedRelease = ReleaseFilters[0];
        NotifySuggestion();
    }

    partial void OnQueryChanged(string value) => RefreshResults();
    partial void OnSelectedCategoryChanged(FeatureGuideCategory? value) => RefreshResults();
    partial void OnSelectedReleaseChanged(FeatureGuideReleaseFilter? value) => RefreshResults();
    partial void OnFeedbackChanged(string value) => OnPropertyChanged(nameof(HasFeedback));

    private void RefreshResults()
    {
        if (_catalog == null) return;
        var terms = FeatureCatalog.Normalize(Query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var kind = SelectedRelease?.Kind;
        var categories = !ShowCategories || SelectedCategory == null ? _catalog.Categories : [SelectedCategory];
        Results = HasFilters
            ? categories.Select(category => new FeatureGuideResults(category.Title, category.Cards.Where(card =>
                (string.IsNullOrEmpty(kind) || card.ReleaseKinds.Contains(kind, StringComparer.Ordinal)) &&
                terms.All(term => card.SearchText.Contains(term, StringComparison.Ordinal))).ToArray()))
                .Where(group => group.Cards.Length > 0).ToArray()
            : [];
        Feedback = "";
        OnPropertyChanged(nameof(HasNoResults));
        OnPropertyChanged(nameof(SearchStatus));
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(ShowSuggestions));
        OnPropertyChanged(nameof(ShowCategories));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        Query = "";
        SelectedCategory = null;
        SelectedRelease = ReleaseFilters.Count == 0 ? null : ReleaseFilters[0];
    }

    [RelayCommand]
    private void NextSuggestion() => MoveSuggestion(1);

    [RelayCommand]
    private void PreviousSuggestion() => MoveSuggestion(-1);

    private void MoveSuggestion(int offset)
    {
        if (_catalog == null) return;
        var count = _catalog.Suggestions.Length;
        _suggestionIndex = (_suggestionIndex + count + offset) % count;
        Feedback = "";
        NotifySuggestion();
    }

    private void NotifySuggestion()
    {
        OnPropertyChanged(nameof(Suggestion));
        OnPropertyChanged(nameof(SuggestionPosition));
    }

    [RelayCommand]
    private void Navigate(FeatureGuideAction? action)
    {
        if (action != null) Feedback = _navigate(action.Target) ? "" : "Этот раздел сейчас недоступен.";
    }

    [RelayCommand]
    private void CopyExample(string? arguments)
    {
        if (string.IsNullOrEmpty(arguments)) return;
        string? path;
        try { path = _findCli(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { path = null; }
        Feedback = path == null
            ? "Для копирования нужен keeppc.exe из этой установки. Пример можно набрать в PowerShell из папки с CLI."
            : _clipboard.TrySetText($"& '{path.Replace("'", "''", StringComparison.Ordinal)}' {arguments}")
                ? "Команда скопирована."
                : "Буфер обмена занят. Попробуйте ещё раз.";
    }
}
