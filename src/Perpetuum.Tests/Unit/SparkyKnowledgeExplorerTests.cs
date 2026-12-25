using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeExplorerTests
{
    [Fact]
    public void Searches_canonical_display_source_and_passage_text_with_kind_and_locale_filters()
    {
        SparkyKnowledgeBundle bundle = Bundle();

        SparkyKnowledgePage canonical = SparkyKnowledgeExplorer.Search(bundle, "def_test_plate", "item", 0, 0, 10);
        SparkyKnowledgePage localized = SparkyKnowledgeExplorer.Search(bundle, "rote platte", "item", 2, 0, 10);
        SparkyKnowledgePage source = SparkyKnowledgeExplorer.Search(bundle, "campaign-brief", "passage", 0, 0, 10);
        SparkyKnowledgePage phrase = SparkyKnowledgeExplorer.Search(bundle, "orbital repair protocol", "passage", 0, 0, 10);

        Assert.Equal("def_test_plate", Assert.Single(canonical.Records).CanonicalKey);
        Assert.Equal("Rote Platte", Assert.Single(localized.Records).DisplayName);
        Assert.Equal(2, source.Records.Count);
        Assert.All(source.Records, record =>
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(record));
            Assert.Equal("campaign-brief", json.RootElement.GetProperty("sourceId").GetString());
        });
        Assert.Equal(2, source.Records.Select(record => record.CanonicalKey).Distinct(StringComparer.Ordinal).Count());
        Assert.Single(phrase.Records);

        SparkyKnowledgeRecordDetail[] passageDetails = source.Records
            .Select(record => SparkyKnowledgeExplorer.GetRecord(bundle, "passage", record.CanonicalKey, 0)!)
            .ToArray();
        Assert.All(passageDetails, detail => Assert.Contains(detail.Fields, field => field.Name == "Source ID" && field.Values.Contains("campaign-brief")));
        string?[] passageTexts = passageDetails.Select(detail => detail.Text).ToArray();
        Assert.Contains("The Orbital Repair Protocol was established by the Syndicate.", passageTexts);
        Assert.Contains("It governs emergency repair operations near the orbital station.", passageTexts);
    }

    [Fact]
    public void Returns_bounded_detail_with_actual_source_and_edit_path()
    {
        SparkyKnowledgeBundle bundle = Bundle();

        var detail = SparkyKnowledgeExplorer.GetRecord(bundle, "item", "def_test_plate", 0);

        Assert.NotNull(detail);
        Assert.Equal("generated item catalog", detail!.Source);
        Assert.Contains("database", detail.Editability, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(detail.Fields, field => field.Name == "Stats" && field.Values.Contains("Armor: 125"));
    }

    [Fact]
    public void Rejects_unbounded_queries_pages_and_unknown_locale_or_kind()
    {
        SparkyKnowledgeBundle bundle = Bundle();

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeExplorer.Search(bundle, new string('x', 129), null, null, 0, 10));
        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeExplorer.Search(bundle, null, null, null, 0, 51));
        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeExplorer.Search(bundle, null, null, null, 5001, 10));
        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeExplorer.Search(bundle, null, "files", null, 0, 10));
        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeExplorer.Search(bundle, null, null, 999, 0, 10));
        Assert.Null(SparkyKnowledgeExplorer.GetRecord(bundle, "item", "missing", 0));
    }

    private static SparkyKnowledgeBundle Bundle()
    {
        const string passageText = "The Orbital Repair Protocol was established by the Syndicate.";
        const string secondPassageText = "It governs emergency repair operations near the orbital station.";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passageText)));
        string secondHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secondPassageText)));
        var translationsEnglish = new Dictionary<string, string> { ["stat_armor"] = "Armor", ["def_test_plate"] = "Standard plate" };
        var translationsGerman = new Dictionary<string, string> { ["stat_armor"] = "Panzerung", ["def_test_plate"] = "Rote Platte" };
        return new SparkyKnowledgeBundle(6,
            new SparkyBundleManifest("bundle-knowledge-test", "revision", DateTimeOffset.UtcNow,
                new Dictionary<int, string> { [0] = "en", [2] = "de" },
                new Dictionary<string, string> { ["campaign-brief"] = "hash" },
                [new SparkyKnowledgeAttribution("campaign-brief", "local-lore", "brief.md", "internal", "Reviewed source", null)]),
            [new SparkySupportedLanguage(0, "English", "en", translationsEnglish), new SparkySupportedLanguage(2, "German", "de", translationsGerman)],
            [new WeaponItem
            {
                DefinitionName = "def_test_plate",
                DisplayName = "Standard plate",
                LocalizedViews = new Dictionary<int, SparkyLocalizedItemView>
                {
                    [0] = new() { DisplayName = "Standard plate", HasLocalizedDisplayName = true, AnswerView = new ItemAnswerView { Stats = [new AnswerStat { FieldId = 1, Label = "Armor", Value = "125", Unit = null }] } },
                    [2] = new() { DisplayName = "Rote Platte", HasLocalizedDisplayName = true, AnswerView = new ItemAnswerView { Stats = [new AnswerStat { FieldId = 1, Label = "Panzerung", Value = "125", Unit = null }] } }
                }
            }],
            [],
            [
                new SparkyKnowledgePassage("campaign-brief", "lore", "r1", hash, passageText, 0, "local-lore"),
                new SparkyKnowledgePassage("campaign-brief", "lore", "r1", secondHash, secondPassageText, 0, "local-lore")
            ],
            new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));
    }
}
