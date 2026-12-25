namespace Perpetuum.ItemStatsExporter;

internal static class SparkyReviewReplayEvaluator
{
    public static IReadOnlyList<SparkyReplayAssertion> EvaluateTurn(
        SparkyEvaluationTurn expected,
        SparkyReplayOutput actual,
        bool? checklistPassed)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        var assertions = new List<SparkyReplayAssertion>();
        bool hasSemanticExpectation = false;

        if (expected.ExpectedScope is { } scope)
        {
            hasSemanticExpectation = true;
            AddStructured(assertions, "scope", scope, actual.Scope, Equal(scope, actual.Scope));
        }
        if (expected.ExpectedIntent is { } intent)
        {
            hasSemanticExpectation = true;
            string? actualIntent = actual.EffectiveIntent ?? actual.Intent;
            AddStructured(assertions, "intent", intent, actualIntent, Equal(intent, actualIntent));
        }
        if (expected.ExpectedEntity is { } entity)
        {
            hasSemanticExpectation = true;
            bool matched = actual.Entities?.Any(value => value.Contains(entity, StringComparison.OrdinalIgnoreCase)) == true ||
                actual.ResolverReferences?.Any(value => value.CanonicalName.Contains(entity, StringComparison.OrdinalIgnoreCase) ||
                    (value.DisplayName?.Contains(entity, StringComparison.OrdinalIgnoreCase) ?? false)) == true;
            AddStructured(assertions, "entity", entity, matched ? "present" : "not present", matched);
        }
        if (expected.ExpectedSourceIds is { Count: > 0 } sourceIds)
        {
            hasSemanticExpectation = true;
            var actualSources = actual.SelectedSourceIds?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            foreach (string sourceId in sourceIds)
                AddStructured(assertions, "source_id", sourceId, actualSources.Contains(sourceId) ? "present" : "not present", actualSources.Contains(sourceId));
        }

        foreach (string property in expected.ExpectedProperties ?? [])
        {
            if (TryEvaluateProperty(property, actual, out string name, out string? expectedValue, out string? actualValue, out bool passed))
            {
                hasSemanticExpectation = true;
                AddStructured(assertions, name, expectedValue!, actualValue, passed);
            }
            else
            {
                AddChecklist(assertions, "review_property", property, checklistPassed);
            }
        }

        foreach (string fact in expected.RequiredFacts ?? [])
            AddChecklist(assertions, "required_fact", fact, checklistPassed);
        foreach (string claim in expected.ForbiddenClaims ?? [])
            AddChecklist(assertions, "forbidden_claim", claim, checklistPassed);

        if (!hasSemanticExpectation && assertions.Count == 0)
            AddChecklist(assertions, "answer_review", "Operator confirms the answer is supported and appropriate.", checklistPassed);

        return assertions;
    }

    private static bool TryEvaluateProperty(
        string property,
        SparkyReplayOutput actual,
        out string name,
        out string? expected,
        out string? value,
        out bool passed)
    {
        name = "review_property";
        expected = property;
        value = null;
        passed = false;
        int colon = property.IndexOf(':');
        if (colon <= 0 || colon == property.Length - 1)
            return false;

        string key = property[..colon].Trim().ToLowerInvariant();
        expected = property[(colon + 1)..].Trim();
        if (expected.Length == 0)
            return false;
        string expectedValue = expected;

        switch (key)
        {
            case "scope":
                name = "scope";
                value = actual.Scope;
                break;
            case "intent":
                name = "intent";
                value = actual.EffectiveIntent ?? actual.Intent;
                break;
            case "entity":
                name = "entity";
                bool entityPresent = actual.Entities?.Any(item => item.Contains(expectedValue, StringComparison.OrdinalIgnoreCase)) == true ||
                    actual.ResolverReferences?.Any(item => item.CanonicalName.Contains(expectedValue, StringComparison.OrdinalIgnoreCase) ||
                        (item.DisplayName?.Contains(expectedValue, StringComparison.OrdinalIgnoreCase) ?? false)) == true;
                value = entityPresent ? "present" : "not present";
                passed = entityPresent;
                return true;
            case "source":
            case "sourceid":
                name = "source_id";
                bool sourcePresent = actual.SelectedSourceIds?.Contains(expectedValue, StringComparer.OrdinalIgnoreCase) == true;
                value = sourcePresent ? "present" : "not present";
                passed = sourcePresent;
                return true;
            case "resolver":
            case "resolveroutcome":
            case "outcome":
                name = "resolver_outcome";
                value = actual.ResolverOutcome;
                break;
            default:
                return false;
        }

        passed = Equal(expected, value);
        return true;
    }

    private static void AddStructured(
        List<SparkyReplayAssertion> assertions,
        string name,
        string expected,
        string? actual,
        bool passed) =>
        assertions.Add(new SparkyReplayAssertion(name, expected, actual, passed));

    private static void AddChecklist(
        List<SparkyReplayAssertion> assertions,
        string name,
        string expected,
        bool? verdict) =>
        assertions.Add(new SparkyReplayAssertion(
            name,
            expected,
            null,
            verdict,
            RequiresOperatorChecklist: true,
            OperatorVerdict: verdict));

    private static bool Equal(string expected, string? actual) =>
        actual is not null && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
}
