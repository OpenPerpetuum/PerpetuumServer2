using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeOverlayTests
{
    private static readonly IReadOnlySet<int> Languages = new HashSet<int> { 0, 1 };

    [Fact]
    public void Accepts_bounded_aliases_for_each_supported_entity_kind_and_localized_passages()
    {
        var errors = SparkyKnowledgeOverlayValidator.Validate(Bundle(), Languages,
        [
            Alias("item", "def_test_item", 0, "short plate"),
            Alias("robot", "def_test_robot", 1, "fast bot"),
            Alias("robotModule", "def_test_module", 0, "small gun"),
            Alias("npc", "def_test_npc", 1, "blue observer"),
            Passage("lore", 1, "The outpost was established by agents.")
        ]);

        Assert.Empty(errors);
    }

    [Fact]
    public void Rejects_duplicate_aliases_unknown_or_wrong_kind_targets_and_unsupported_languages()
    {
        var errors = SparkyKnowledgeOverlayValidator.Validate(Bundle(), Languages,
        [
            Alias("item", "def_test_item", 0, "same name"),
            Alias("item", "def_test_item", 0, "SAME   NAME"),
            Alias("robot", "def_missing", 0, "unknown bot"),
            Alias("npc", "def_test_item", 0, "item called npc"),
            Alias("npc", "def_test_npc", 99, "bad language")
        ]);

        Assert.Contains(errors, error => error.Contains("duplicate", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("canonical", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("LanguageId", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_mixed_fields_missing_provenance_controls_and_unbounded_values()
    {
        var errors = SparkyKnowledgeOverlayValidator.Validate(Bundle(), Languages,
        [
            Alias("item", "def_test_item", 0, "bad alias") with { Text = "not allowed" },
            Alias("item", "def_test_item", 0, "missing provenance") with { Provenance = " " },
            Alias("item", "def_test_item", 0, "bad\nphrase"),
            Passage("science", 0, "unsupported category"),
            Passage("mechanics", 0, "bad\u0001text"),
            Passage("lore", 0, new string('x', 1601)),
            Passage("lore", 0, "valid text") with { Provenance = new string('p', 301) }
        ]);

        Assert.Contains(errors, error => error.Contains("fields", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Provenance", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("control", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("SourceCategory", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("1600", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("300", StringComparison.Ordinal));
    }

    [Fact]
    public void Caps_overlay_count_passage_count_and_duplicate_ids()
    {
        var overlays = Enumerable.Range(0, 17)
            .Select(index => Passage("lore", 0, $"passage {index}", $"passage-{index}"))
            .ToList();
        overlays.Add(Alias("item", "def_test_item", 0, "another item alias", "passage-0"));
        overlays.AddRange(Enumerable.Range(0, 15)
            .Select(index => Alias("item", "def_test_item", 1, $"alias {index}", $"alias-{index}")));

        var errors = SparkyKnowledgeOverlayValidator.Validate(Bundle(), Languages, overlays);

        Assert.Contains(errors, error => error.Contains("32", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("16", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("OverlayId", StringComparison.Ordinal));
    }

    private static SparkyKnowledgeOverlay Alias(string kind, string canonical, int language, string phrase, string? id = null) => new(
        id ?? Guid.NewGuid().ToString("N"), "entity_alias", language, phrase, kind, canonical,
        null, null, "checked against the game catalog");

    private static SparkyKnowledgeOverlay Passage(string category, int language, string text, string? id = null) => new(
        id ?? Guid.NewGuid().ToString("N"), "curated_passage", language, null, null, null,
        category, text, "operator reviewed source note");

    private static SparkyKnowledgeBundle Bundle()
    {
        var manifest = new SparkyBundleManifest("bundle-test", "test", DateTimeOffset.UtcNow, new Dictionary<int, string>(), new Dictionary<string, string>());
        return new SparkyKnowledgeBundle(6, manifest,
            [new SparkySupportedLanguage(0, "English", "hash", new Dictionary<string, string>()), new SparkySupportedLanguage(1, "German", "hash", new Dictionary<string, string>())],
            [new WeaponItem { DefinitionName = "def_test_item", DisplayName = "Test item" }], [], [],
            new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []))
        {
            Robots = [new SparkyRobotRecord("def_test_robot", [], [], [], new Dictionary<int, SparkyLocalizedRobotView>())],
            RobotModules = [new SparkyRobotModuleRecord("def_test_module", new Dictionary<int, SparkyLocalizedRobotModuleView>())],
            Npcs = [new SparkyNpcRecord("def_test_npc", new Dictionary<int, SparkyLocalizedNpcView>())]
        };
    }
}
