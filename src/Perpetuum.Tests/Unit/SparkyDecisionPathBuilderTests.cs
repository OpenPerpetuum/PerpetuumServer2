using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyDecisionPathBuilderTests
{
    [Fact]
    public void Builds_a_stable_pipeline_for_route_retrieval_answer_and_delivery()
    {
        var timeline = Timeline(
            Event("Discord", "queue", "queued"),
            Event("AI", "interpretation", "completed") with
            {
                RouteDecision = new SparkyRouteDecisionDiagnostics("route_alias", "literal_alias_match", "robot stats")
            },
            Event("AI", "retrieval", "completed") with
            {
                SelectedSourceIds = ["robot:arbalest"],
                ResolverDiagnostics = new SparkyResolverDiagnostics(
                    "robot_stats", "robot", "resolved", References: [new("def_arbalest", "Arbalest")])
            },
            Event("AI", "answer", "answered"),
            Event("Discord", "delivery", "sent"));

        SparkyDecisionPath path = SparkyDecisionPathBuilder.Build(timeline, contentAvailable: true);

        Assert.Equal(new[] { "ingress", "interpretation", "retrieval", "answer", "delivery" }, path.Nodes.Select(node => node.Stage));
        Assert.Equal("route_selected_by_alias", path.Nodes[1].DecisionCode);
        Assert.Equal("resolver_found_requested_data", path.Nodes[2].SummaryCode);
        Assert.Equal("robot:arbalest", Assert.Single(path.Nodes[2].SelectedSourceIds!));
        Assert.Equal("Arbalest", Assert.Single(path.Nodes[2].References!).DisplayName);
        Assert.Equal("delivery_succeeded", path.Nodes[4].DecisionCode);
    }

    [Fact]
    public void Shows_parsed_and_effective_route_with_query_and_candidates_only_when_content_is_available()
    {
        var timeline = Timeline(
            Event("AI", "interpretation", "completed") with
            {
                Intent = "MechanicsLore",
                Focus = "General",
                EntityCandidates = ["Nia", "Theseus"],
                SearchQuery = "who is Nia",
                RouteDecision = new SparkyRouteDecisionDiagnostics("model", "model_interpretation")
            },
            Event("AI", "retrieval", "completed") with
            {
                SearchQuery = "who is Nia in the campaign",
                EffectiveIntent = "MechanicsLore",
                EffectiveFocus = "General",
                SelectedSourceIds = ["lore-nia"]
            });

        SparkyDecisionPath captured = SparkyDecisionPathBuilder.Build(timeline, contentAvailable: true);
        SparkyDecisionPath metadataOnly = SparkyDecisionPathBuilder.Build(timeline, contentAvailable: false);

        Assert.Equal("MechanicsLore", captured.Nodes[1].ParsedIntent);
        Assert.Equal("MechanicsLore", captured.Nodes[1].EffectiveIntent);
        Assert.Equal("General", captured.Nodes[1].Focus);
        Assert.Equal(["Nia", "Theseus"], captured.Nodes[1].Candidates);
        Assert.Equal("who is Nia in the campaign", captured.Nodes[2].Query);
        Assert.Null(metadataOnly.Nodes[2].Query);
        Assert.Null(metadataOnly.Nodes[1].Candidates);
    }

    [Fact]
    public void Distinguishes_known_unsupported_family_ranking_from_entity_not_found()
    {
        SparkyDecisionPath unsupported = SparkyDecisionPathBuilder.Build(Timeline(
            Event("AI", "retrieval", "completed") with
            {
                ResolverDiagnostics = new SparkyResolverDiagnostics(
                    "npc_loot", "item", "unsupported", "npc_item_family_ranking_unsupported")
            }), contentAvailable: true);
        SparkyDecisionPath notFound = SparkyDecisionPathBuilder.Build(Timeline(
            Event("AI", "retrieval", "completed") with
            {
                ResolverDiagnostics = new SparkyResolverDiagnostics("npc_loot", "item", "not_found")
            }), contentAvailable: true);

        Assert.Equal("unsupported_npc_item_family_ranking", unsupported.Nodes[2].SummaryCode);
        Assert.Equal("resolver_did_not_find_entity", notFound.Nodes[2].SummaryCode);
    }

    [Fact]
    public void Model_failure_after_retrieval_keeps_prior_sources_and_marks_delivery_unobserved()
    {
        SparkyDecisionPath path = SparkyDecisionPathBuilder.Build(Timeline(
            Event("AI", "retrieval", "completed") with
            {
                SelectedSourceIds = ["lore-archer-and-weasel"],
                ResolverDiagnostics = new SparkyResolverDiagnostics("lore_search", "passage", "resolved")
            },
            Event("AI", "answer", "timeout")), contentAvailable: false);

        Assert.Equal("lore-archer-and-weasel", Assert.Single(path.Nodes[2].SelectedSourceIds!));
        Assert.Equal("answer_generation_failed", path.Nodes[3].DecisionCode);
        Assert.Equal("delivery_not_observed", path.Nodes[4].DecisionCode);
        Assert.Null(path.Nodes[2].References);
    }

    [Fact]
    public void Delivery_failure_is_separate_from_successful_answer_generation()
    {
        SparkyDecisionPath path = SparkyDecisionPathBuilder.Build(Timeline(
            Event("AI", "answer", "answered"),
            Event("Game", "delivery", "failed")), contentAvailable: false);

        Assert.Equal("answer_generated", path.Nodes[3].DecisionCode);
        Assert.Equal("delivery_failed", path.Nodes[4].DecisionCode);
    }

    [Fact]
    public void Preserves_a_valid_non_success_outcome_instead_of_labeling_it_completed()
    {
        SparkyDecisionPath path = SparkyDecisionPathBuilder.Build(Timeline(
            Event("AI", "retrieval", "not_found") with
            {
                ResolverDiagnostics = new SparkyResolverDiagnostics("item_stats", "item", "not_found")
            },
            Event("AI", "answer", "not_found")), contentAvailable: false);

        Assert.Equal("not_found", path.Nodes[2].Status);
        Assert.Equal("not_found", path.Nodes[3].Status);
        Assert.Equal("answer_generation_failed", path.Nodes[3].DecisionCode);
    }

    [Fact]
    public void Distinguishes_dropped_and_rejected_requests_from_queued_requests()
    {
        SparkyDecisionPath dropped = SparkyDecisionPathBuilder.Build(Timeline(
            Event("Game", "queue", "dropped") with { DetailCode = "queue_full" }), contentAvailable: false);
        SparkyDecisionPath rejected = SparkyDecisionPathBuilder.Build(Timeline(
            Event("Discord", "queue", "rejected") with { DetailCode = "question_too_long" }), contentAvailable: false);

        Assert.Equal("dropped", dropped.Nodes[0].Status);
        Assert.Equal("request_dropped", dropped.Nodes[0].DecisionCode);
        Assert.Equal("request_dropped", dropped.Nodes[0].SummaryCode);
        Assert.Equal("rejected", rejected.Nodes[0].Status);
        Assert.Equal("request_rejected", rejected.Nodes[0].DecisionCode);
        Assert.Equal("request_rejected", rejected.Nodes[0].SummaryCode);
    }

    [Fact]
    public void Missing_stages_are_explicit_and_uncaptured_text_is_not_projected()
    {
        SparkyDecisionPath path = SparkyDecisionPathBuilder.Build(Timeline(
            Event("AI", "interpretation", "completed") with
            {
                RouteDecision = new SparkyRouteDecisionDiagnostics("route_alias", "literal_alias_match", "secret phrase")
            },
            Event("AI", "retrieval", "completed") with
            {
                ResolverDiagnostics = new SparkyResolverDiagnostics("item_stats", "item", "not_found",
                    References: [new("private-definition", "Private Display")])
            }), contentAvailable: false);

        Assert.Equal("answer_not_reached", path.Nodes[3].DecisionCode);
        Assert.Equal("delivery_not_observed", path.Nodes[4].DecisionCode);
        Assert.Null(path.Nodes[1].References);
        Assert.Null(path.Nodes[2].References);
    }

    private static SparkyTraceTimeline Timeline(params SparkyTraceEvent[] events) =>
        new(Guid.NewGuid(), SparkyApiProfile.Dev, events);

    private static SparkyTraceEvent Event(string source, string stage, string outcome) =>
        new(Guid.NewGuid(), Guid.NewGuid(), source, stage, outcome, DateTimeOffset.UtcNow);
}
