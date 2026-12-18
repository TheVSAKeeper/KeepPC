using System.IO;
using System.Text.Json;
using MahApps.Metro.IconPacks;

namespace KeepPC.Wpf.ViewModels;

public sealed record FeatureGuideTarget(string Page, string? Section, string? Resource);

public sealed record FeatureGuideAction(string Label, string Page, string? Section, string? Resource)
{
    public FeatureGuideTarget Target => new(Page, Section, Resource);
}

public sealed record FeatureGuideCard(string Id, string Title, string Summary, string Usage, string Limits,
    string[] Refs, string? Keywords, FeatureGuideAction? Action, string[]? Commands)
{
    internal string SearchText { get; set; } = "";
    internal string[] ReleaseKinds { get; set; } = [];
    public string? Badge { get; internal set; }
    public bool HasBadge => Badge != null;
    public bool HasAction => Action != null;
}

public sealed record FeatureGuideCategory(string Id, string Title, string Icon, string Summary, FeatureGuideCard[] Cards)
{
    public PackIconLucideKind IconKind => Enum.Parse<PackIconLucideKind>(Icon);
}

internal sealed class FeatureCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static FeatureCatalog Load()
    {
        using var stream = typeof(FeatureCatalog).Assembly.GetManifestResourceStream("KeepPC.FeatureCatalog")
            ?? throw new InvalidDataException("Нет встроенного каталога возможностей KeepPC.");
        var catalog = JsonSerializer.Deserialize<CatalogData>(stream, JsonOptions)
            ?? throw new InvalidDataException("Не удалось прочитать каталог возможностей KeepPC.");
        return new FeatureCatalog(catalog);
    }

    private FeatureCatalog(CatalogData catalog)
    {
        var registry = catalog.Registry.SelectMany(group => group.Entries).ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var cards = catalog.Categories.SelectMany(category => category.Cards).ToDictionary(card => card.Id, StringComparer.Ordinal);
        LatestRelease = catalog.LatestRelease;
        Categories = catalog.Categories;
        Suggestions = catalog.Try.Select(id => cards[id]).ToArray();

        foreach (var category in Categories)
        {
            foreach (var card in category.Cards)
            {
                var entries = card.Refs.Select(id => registry[id]).ToArray();
                card.SearchText = Normalize(string.Join(' ', new[]
                {
                    category.Title, card.Title, card.Summary, card.Usage, card.Limits, card.Keywords, card.Action?.Label,
                    string.Join(' ', card.Commands ?? []), string.Join(' ', card.Refs),
                    string.Join(' ', entries.Select(entry => entry.Description))
                }));
                card.ReleaseKinds = entries.Where(entry => entry.Release?.Version == LatestRelease)
                    .Select(entry => entry.Release!.Kind).Distinct(StringComparer.Ordinal).ToArray();
                card.Badge = card.ReleaseKinds.Contains("new", StringComparer.Ordinal) ? $"Новое в {LatestRelease}"
                    : card.ReleaseKinds.Contains("updated", StringComparer.Ordinal) ? $"Обновлено в {LatestRelease}" : null;
            }
        }
    }

    public string LatestRelease { get; }
    public FeatureGuideCategory[] Categories { get; }
    public FeatureGuideCard[] Suggestions { get; }

    internal static string Normalize(string text) => text.ToLowerInvariant().Replace('ё', 'е');

    private sealed record CatalogData(string LatestRelease, string[] Try, RegistryGroup[] Registry, FeatureGuideCategory[] Categories);
    private sealed record RegistryGroup(RegistryEntry[] Entries);
    private sealed record RegistryEntry(string Id, string Description, ReleaseChange? Release);
    private sealed record ReleaseChange(string Version, string Kind);
}
