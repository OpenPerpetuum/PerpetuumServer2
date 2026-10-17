using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyAnswerRouterDiagnosticsTests
{
    [Fact]
    public void Structured_recipe_success_is_recorded_as_a_resolved_item_recipe()
    {
        var interpretation = new SparkyQuestionInterpretation(
            0, SparkyIntent.StructuredItem, "recipe for t4 medium plate", RequestedAnswerType: "FullRecipe");
        var answer = new SparkyAnswerResult("answered", "recipe answer", "T4 medium plate", 0);

        SparkyResolverDiagnostics diagnostics = SparkyAnswerRouter.CreateResolverDiagnostics(interpretation, answer);

        Assert.Equal("item_recipe", diagnostics.Operation);
        Assert.Equal("item", diagnostics.EntityKind);
        Assert.Equal("resolved", diagnostics.OutcomeCode);
        Assert.Equal("T4 medium plate", Assert.Single(diagnostics.References!).CanonicalName);
    }

    [Fact]
    public void Missing_exact_item_remains_not_found_and_is_not_labeled_as_unsupported()
    {
        var interpretation = new SparkyQuestionInterpretation(
            0, SparkyIntent.StructuredItem, "stats for t9 medium plate", RequestedAnswerType: "Stats");
        var answer = new SparkyAnswerResult("not_found", "clarification", null, 0);

        SparkyResolverDiagnostics diagnostics = SparkyAnswerRouter.CreateResolverDiagnostics(interpretation, answer);

        Assert.Equal("item_stats", diagnostics.Operation);
        Assert.Equal("not_found", diagnostics.OutcomeCode);
        Assert.Null(diagnostics.CapabilityCode);
    }

    [Fact]
    public void Empty_lore_retrieval_is_distinguished_from_a_missing_catalog_entity()
    {
        var interpretation = new SparkyQuestionInterpretation(0, SparkyIntent.MechanicsLore, "who is Theseus?");
        var answer = new SparkyAnswerResult("answered", "clarification", null, 0, SelectedSourceIds: []);

        SparkyResolverDiagnostics diagnostics = SparkyAnswerRouter.CreateResolverDiagnostics(interpretation, answer);

        Assert.Equal("lore_search", diagnostics.Operation);
        Assert.Equal("passage", diagnostics.EntityKind);
        Assert.Equal("missing_evidence", diagnostics.OutcomeCode);
    }

    [Fact]
    public void Explicit_capability_gap_is_a_valid_diagnostic_value()
    {
        var diagnostics = new SparkyResolverDiagnostics(
            "npc_loot", "item", "unsupported", "npc_item_family_ranking_unsupported");
        var traceEvent = new SparkyTraceEvent(
            Guid.NewGuid(), Guid.NewGuid(), "AI", "retrieval", "completed", DateTimeOffset.UtcNow,
            ResolverDiagnostics: diagnostics);

        Assert.True(SparkyTraceEventValidator.IsValidStoreEvent(traceEvent));
        Assert.Equal("unsupported", diagnostics.OutcomeCode);
        Assert.Equal("npc_item_family_ranking_unsupported", diagnostics.CapabilityCode);
    }
}
