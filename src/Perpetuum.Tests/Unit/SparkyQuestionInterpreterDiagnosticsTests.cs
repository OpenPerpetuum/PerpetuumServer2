using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyQuestionInterpreterDiagnosticsTests
{
    [Fact]
    public void Model_route_without_alias_is_reported_without_changing_interpretation()
    {
        var interpretation = new SparkyQuestionInterpretation(
            0,
            SparkyIntent.MechanicsLore,
            "what happened to the agent",
            RouteDecision: new SparkyRouteDecisionDiagnostics("model", "model_interpretation"));

        SparkyQuestionInterpretation result = SparkyQuestionInterpreter.ApplyRouteAliases(
            "what happened to the agent",
            interpretation,
            [new SparkyRouteAlias("full recipe", SparkyIntent.StructuredItem, LanguageId: 0)]);

        Assert.Equal(SparkyIntent.MechanicsLore, result.Intent);
        Assert.Equal(new SparkyRouteDecisionDiagnostics("model", "model_interpretation"), result.RouteDecision);
    }

    [Fact]
    public void Matching_literal_alias_is_reported_as_the_selected_route()
    {
        var interpretation = new SparkyQuestionInterpretation(
            0,
            SparkyIntent.MechanicsLore,
            "show a full recipe",
            RouteDecision: new SparkyRouteDecisionDiagnostics("model", "model_interpretation"));

        SparkyQuestionInterpretation result = SparkyQuestionInterpreter.ApplyRouteAliases(
            "show a full recipe",
            interpretation,
            [new SparkyRouteAlias("full recipe", SparkyIntent.StructuredItem, LanguageId: 0)]);

        Assert.Equal(SparkyIntent.StructuredItem, result.Intent);
        Assert.Equal(new SparkyRouteDecisionDiagnostics("route_alias", "literal_alias_match", "full recipe"), result.RouteDecision);
    }

    [Fact]
    public void Language_mismatched_alias_does_not_override_or_replace_the_model_decision()
    {
        var interpretation = new SparkyQuestionInterpretation(
            0,
            SparkyIntent.MechanicsLore,
            "show a recipe",
            RouteDecision: new SparkyRouteDecisionDiagnostics("model", "model_interpretation"));

        SparkyQuestionInterpretation result = SparkyQuestionInterpreter.ApplyRouteAliases(
            "show a recipe",
            interpretation,
            [new SparkyRouteAlias("recipe", SparkyIntent.StructuredItem, LanguageId: 1)]);

        Assert.Equal(SparkyIntent.MechanicsLore, result.Intent);
        Assert.Equal(new SparkyRouteDecisionDiagnostics("model", "model_interpretation"), result.RouteDecision);
    }

    [Fact]
    public void Excluded_literal_alias_is_explained_without_applying_it()
    {
        var interpretation = new SparkyQuestionInterpretation(
            0,
            SparkyIntent.MechanicsLore,
            "explain recipe lore",
            RouteDecision: new SparkyRouteDecisionDiagnostics("model", "model_interpretation"));

        SparkyQuestionInterpretation result = SparkyQuestionInterpreter.ApplyRouteAliases(
            "explain recipe lore",
            interpretation,
            [new SparkyRouteAlias("recipe", SparkyIntent.StructuredItem, LanguageId: 0, ExcludedPhrases: ["recipe lore"])]);

        Assert.Equal(SparkyIntent.MechanicsLore, result.Intent);
        Assert.Equal(new SparkyRouteDecisionDiagnostics("model", "excluded_alias_phrase", "recipe"), result.RouteDecision);
    }
}
