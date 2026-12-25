using System.Text.Json;
using System.Text.Json.Serialization;
using Perpetuum.ItemStatsExporter;
using Perpetuum.Services.Sparky;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceReviewPatchTests
{
    [Fact]
    public void Route_alias_patch_accepts_supported_values_and_rejects_duplicate_or_unsupported_targets()
    {
        SparkyProfileSnapshot target = CreateSnapshot();
        SparkyReviewPatch valid = new SparkyRouteAliasPatch(new SparkyRouteAlias("my robot stats", SparkyIntent.StructuredRobot, 10, 0));
        Assert.True(SparkyTraceReviewValidator.TryValidatePatch(valid, target, out IReadOnlyList<string> errors));
        Assert.Empty(errors);

        var existing = target with
        {
            Configuration = target.Configuration with { RouteAliases = [new SparkyRouteAlias("my robot stats", SparkyIntent.StructuredRobot, 0, 0)] }
        };
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(valid, existing, out errors));
        Assert.NotEmpty(errors);

        var unsupportedIntent = new SparkyRouteAliasPatch(new SparkyRouteAlias("anything", SparkyIntent.Unsupported, 0, 0));
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(unsupportedIntent, target, out errors));
    }

    [Fact]
    public void Entity_alias_patch_requires_one_canonical_target_and_supported_language()
    {
        SparkyProfileSnapshot target = CreateSnapshot();
        var valid = new SparkyEntityAliasPatch("blue plate", "item", 0, "def_test_item");
        Assert.True(SparkyTraceReviewValidator.TryValidatePatch(valid, target, out IReadOnlyList<string> errors));
        Assert.Empty(errors);

        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            valid with { CanonicalDefinitionName = "missing" }, target, out errors));
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            valid with { LanguageId = 999 }, target, out errors));

        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            valid with { Phrase = "Test item" }, target, out errors));

        var ambiguousBundle = target.Bundle with
        {
            Items = [
                .. target.Bundle.Items,
                new WeaponItem { DefinitionName = "def_other_item", DisplayName = "Shared item name" }
            ]
        };
        var ambiguousTarget = target with { Bundle = ambiguousBundle };
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            valid with { Phrase = "Shared item name", CanonicalDefinitionName = "def_test_item" }, ambiguousTarget, out errors));
    }

    [Fact]
    public void Patch_validation_rejects_live_targets_and_duplicate_existing_overlay_aliases()
    {
        SparkyProfileSnapshot target = CreateSnapshot();
        var liveTarget = target with { Profile = SparkyApiProfile.Live };
        var routePatch = new SparkyRouteAliasPatch(new SparkyRouteAlias("robot stat info", SparkyIntent.StructuredRobot, 0, 0));
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(routePatch, liveTarget, out _));

        SparkyKnowledgeOverlay existingAlias = new("existing-alias", "entity_alias", 0, "blue plate", "item",
            "def_test_item", null, null, "operator supplied alias");
        var withAlias = target with
        {
            Configuration = target.Configuration with { KnowledgeOverlays = [existingAlias] }
        };
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            new SparkyEntityAliasPatch("blue plate", "item", 0, "def_test_item"), withAlias, out _));
    }

    [Fact]
    public void Retrieval_and_answer_generation_patches_obey_existing_profile_bounds()
    {
        SparkyProfileSnapshot target = CreateSnapshot();
        var validRetrieval = new SparkyRetrievalSettingsPatch(new SparkyRetrievalSettings(4, 3000, 0.4, ["mechanics", "lore"]));
        Assert.True(SparkyTraceReviewValidator.TryValidatePatch(validRetrieval, target, out IReadOnlyList<string> errors));

        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            new SparkyRetrievalSettingsPatch(new SparkyRetrievalSettings(4, 3000, 0.4, ["mechanics", "mechanics"])), target, out errors));
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            new SparkyAnswerGenerationSettingsPatch(double.PositiveInfinity, null), target, out errors));
        Assert.False(SparkyTraceReviewValidator.TryValidatePatch(
            new SparkyAnswerGenerationSettingsPatch(null, 1.1), target, out errors));
    }

    [Fact]
    public void Typed_patch_json_rejects_unknown_fields_and_unknown_discriminators()
    {
        JsonSerializerOptions options = CreatePatchJsonOptions();
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SparkyReviewPatch>(
            """{"type":"route_alias","alias":{"phrase":"stats","intent":"StructuredRobot","unknown":"x"}}""", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SparkyReviewPatch>(
            """{"type":"execute_sql","sql":"select 1"}""", options));
    }

    [Fact]
    public void Patch_application_creates_only_a_dev_configuration_copy()
    {
        SparkyProfileSnapshot target = CreateSnapshot();
        var patch = new SparkyRouteAliasPatch(new SparkyRouteAlias("new robot stats", SparkyIntent.StructuredRobot, 0, 0));

        Assert.True(SparkyTraceReviewValidator.TryApplyPatch(patch, target, out SparkyProfileDraft? candidate, out IReadOnlyList<string> errors));

        Assert.Empty(errors);
        Assert.Empty(target.Configuration.RouteAliases);
        Assert.Single(candidate!.RouteAliases);
    }

    [Fact]
    public void Candidate_merge_conflicts_only_when_the_same_configuration_value_differs()
    {
        var temperatureA = new SparkyAnswerGenerationSettingsPatch(0.2, null);
        var temperatureB = new SparkyAnswerGenerationSettingsPatch(0.4, null);
        var topP = new SparkyAnswerGenerationSettingsPatch(null, 0.8);
        var routeA = new SparkyRouteAliasPatch(new SparkyRouteAlias("robot stats", SparkyIntent.StructuredRobot, 0, 0));
        var routeB = new SparkyRouteAliasPatch(new SparkyRouteAlias("robot stats", SparkyIntent.StructuredItem, 0, 0));

        Assert.True(SparkyTraceReviewService.HasPatchConflicts([temperatureA, temperatureB]));
        Assert.True(SparkyTraceReviewService.HasPatchConflicts([routeA, routeB]));
        Assert.False(SparkyTraceReviewService.HasPatchConflicts([temperatureA, topP]));
        Assert.False(SparkyTraceReviewService.HasPatchConflicts([temperatureA, temperatureA]));
    }

    private static JsonSerializerOptions CreatePatchJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static SparkyProfileSnapshot CreateSnapshot()
    {
        const string version = "bundle-1234567890abcdef";
        var bundle = new SparkyKnowledgeBundle(SparkyKnowledgeBundle.CurrentSchemaVersion,
            new SparkyBundleManifest(version, "revision", DateTimeOffset.UtcNow,
                new Dictionary<int, string> { [0] = "english-hash" }, new Dictionary<string, string>()),
            [new SparkySupportedLanguage(0, "English", "english-hash", new Dictionary<string, string>())],
            [new WeaponItem { DefinitionName = "def_test_item", DisplayName = "Test item" }], [], [],
            new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));
        var configuration = SparkyProfileDraft.CreateDefault("test-model", version, 2000, 500, 30, 2, true, 30, 90);
        return new SparkyProfileSnapshot(SparkyApiProfile.Dev, "dev-r1", DateTimeOffset.UtcNow, configuration, bundle);
    }
}
