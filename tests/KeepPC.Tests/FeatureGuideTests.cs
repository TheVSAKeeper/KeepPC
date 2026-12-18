using System.Text.Json.Nodes;
using KeepPC.Updates;
using KeepPC.Wpf.ViewModels;
using KeepShell.Services.Platform;

namespace KeepPC.Tests;

public sealed class FeatureGuideTests
{
    [Test]
    [Arguments(" RAM ", "memory")]
    [Arguments("ОЗУ", "memory")]
    [Arguments("память", "memory")]
    [Arguments("shift пауза", "past-sample")]
    [Arguments("history --last 5m", "export-history")]
    [Arguments("history --sample", "agent-sample")]
    public async Task SearchesAcrossCategoriesImmediately(string query, string expected)
    {
        var guide = CreateGuide();
        guide.Open();
        guide.SelectedCategory = guide.Categories.Single(category => category.Id == "installation");
        guide.Query = query;
        await Assert.That(guide.Results.SelectMany(group => group.Cards).Any(card => card.Id == expected)).IsTrue();
        guide.Query = "несуществующий запрос 91284";
        await Assert.That(guide.HasNoResults).IsTrue();
        guide.Query = " ";
        await Assert.That(guide.Results.Single().Title).IsEqualTo("Установка и обновления");
    }

    [Test]
    public async Task CatalogOpensLazilyAndSuggestionsWrapManually()
    {
        var guide = CreateGuide();
        await Assert.That(guide.Categories.Count).IsEqualTo(0);
        await Assert.That(guide.Suggestion).IsNull();
        guide.Open();
        await Assert.That(guide.Categories.Select(category => category.Id).ToArray()).IsEquivalentTo(
            ["monitoring", "history", "processes", "comparison", "diagnostics", "interface", "cli-agents", "installation"]);
        await Assert.That(guide.Categories.All(category => Enum.IsDefined(category.IconKind))).IsTrue();
        var first = guide.Suggestion;
        guide.PreviousSuggestionCommand.Execute(null);
        await Assert.That(guide.Suggestion?.Id).IsEqualTo("agent-sample");
        guide.Open();
        await Assert.That(guide.Suggestion?.Id).IsEqualTo("agent-sample");
        guide.NextSuggestionCommand.Execute(null);
        await Assert.That(guide.Suggestion).IsSameReferenceAs(first);
    }

    [Test]
    [Arguments("new")]
    [Arguments("updated")]
    public async Task ReleaseFilterUsesPublishedChanges(string kind)
    {
        using var stream = typeof(FeatureCatalog).Assembly.GetManifestResourceStream("KeepPC.FeatureCatalog")!;
        var root = (await JsonNode.ParseAsync(stream))!;
        var version = root["latestRelease"]!.GetValue<string>();
        var changes = root["registry"]!.AsArray().SelectMany(group => group!["entries"]!.AsArray())
            .Where(entry => entry!["release"]?["version"]?.GetValue<string>() == version)
            .ToDictionary(entry => entry!["id"]!.GetValue<string>(),
                entry => entry!["release"]!["kind"]!.GetValue<string>(), StringComparer.Ordinal);
        var guide = CreateGuide();
        guide.Open();
        guide.SelectedRelease = guide.ReleaseFilters.Single(filter => filter.Kind == kind);
        var expected = guide.Categories.SelectMany(category => category.Cards)
            .Where(card => card.Refs.Any(id => changes.GetValueOrDefault(id) == kind)).ToArray();
        var matches = guide.Results.SelectMany(group => group.Cards).ToArray();
        await Assert.That(matches.Select(card => card.Id).SequenceEqual(expected.Select(card => card.Id))).IsTrue();
        foreach (var card in matches)
        {
            bool added = card.Refs.Any(id => changes.GetValueOrDefault(id) == "new");
            await Assert.That(card.Badge).IsEqualTo(added ? $"Новое в {version}" : $"Обновлено в {version}");
        }
        guide.Query = "размер несуществующего виджета";
        await Assert.That(guide.HasNoResults).IsTrue();
        guide.ClearFiltersCommand.Execute(null);
        await Assert.That(guide.ShowSuggestions).IsTrue();
        await Assert.That(guide.HasFilters).IsFalse();
    }

    [Test]
    public async Task NavigationPassesSettingsSectionAndResource()
    {
        var targets = new List<FeatureGuideTarget>();
        var guide = new FeatureGuideViewModel(new ClipboardDouble(), target =>
        {
            targets.Add(target);
            return target.Page == "monitor";
        });
        guide.Open();
        var cards = guide.Categories.SelectMany(category => category.Cards).ToDictionary(card => card.Id, StringComparer.Ordinal);
        guide.NavigateCommand.Execute(cards["theme-buttons"].Action);
        await Assert.That(guide.HasFeedback).IsTrue();
        guide.NavigateCommand.Execute(cards["memory"].Action);
        await Assert.That(guide.HasFeedback).IsFalse();
        await Assert.That(targets[0]).IsEqualTo(new FeatureGuideTarget("settings", "appearance", null));
        await Assert.That(targets[1]).IsEqualTo(new FeatureGuideTarget("monitor", null, "ram"));
    }

    [Test]
    public async Task CopyRequiresCliFromInstallationAndQuotesPowerShellPath()
    {
        var clipboard = new ClipboardDouble();
        var root = Directory.CreateTempSubdirectory("KeepPC user's guide ");
        try
        {
            var cli = Path.Combine(root.FullName, "keeppc.exe");
            var desktop = Path.Combine(root.CreateSubdirectory("desktop").FullName, "KeepPC.Desktop.exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "KeepPC.Desktop.dll"), desktop);
            var lookups = 0;
            var guide = new FeatureGuideViewModel(clipboard, _ => false, () =>
            {
                lookups++;
                return ProductInstallation.FromDesktop(desktop).Cli;
            });
            guide.Open();
            guide.Query = "history";
            await Assert.That(lookups).IsEqualTo(0);
            await File.WriteAllTextAsync(cli, "other", TestContext.Current!.Execution.CancellationToken);
            guide.CopyExampleCommand.Execute("history --last 5m --json > history.json");
            await Assert.That(clipboard.Text).IsNull();
            await Assert.That(guide.Feedback).Contains("нужен keeppc.exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "keeppc.dll"), cli, true);
            guide.CopyExampleCommand.Execute("history --last 5m --json > history.json");
            await Assert.That(clipboard.Text).IsEqualTo($"& '{cli.Replace("'", "''", StringComparison.Ordinal)}' history --last 5m --json > history.json");
            clipboard.Available = false;
            guide.CopyExampleCommand.Execute("--help");
            await Assert.That(guide.Feedback).Contains("Буфер обмена занят");
        }
        finally { root.Delete(true); }
    }

    private static FeatureGuideViewModel CreateGuide() => new(new ClipboardDouble(), _ => false);

    private sealed class ClipboardDouble : IClipboardService
    {
        public string? Text { get; private set; }
        public bool Available { get; set; } = true;

        public bool TrySetText(string? text)
        {
            if (!Available) return false;
            Text = text;
            return true;
        }
    }
}
