namespace Perpetuum.ItemStatsExporter;

internal static class SparkyConversationUpdateFactory
{
    public static SparkyConversationUpdate Create(
        string question,
        SparkyQuestionInterpretation interpretation,
        SparkyAnswerResult answer)
    {
        var candidates = (answer.Candidates ?? [])
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
            .Select(candidate => candidate.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(SparkyApiRequest.MaximumCandidates)
            .ToArray();
        bool candidatesWereOffered = answer.Status is "answered" or "ambiguous" or "not_found" &&
                                     !string.IsNullOrWhiteSpace(answer.Answer) &&
                                     candidates.Length > 0 &&
                                     candidates.All(candidate => answer.Answer.Contains(candidate, StringComparison.OrdinalIgnoreCase));

        var pending = candidatesWereOffered
            ? new SparkyPendingClarification(
                question,
                interpretation.RequestedAnswerType ?? InferRequestedAnswerType(question, interpretation, answer),
                candidates)
            : null;

        return new SparkyConversationUpdate(
            interpretation.ContextSummary,
            answer.Item,
            pending);
    }

    private static string InferRequestedAnswerType(
        string question,
        SparkyQuestionInterpretation interpretation,
        SparkyAnswerResult answer)
    {
        string query = string.Join(' ', question, interpretation.EnglishSearchQuery).ToLowerInvariant();
        string? effectiveFocus = answer.EffectiveFocus switch
        {
            nameof(SparkyNpcQuestionFocus.Stats) when answer.EffectiveIntent == nameof(SparkyIntent.StructuredNpc) => "NpcStats",
            nameof(SparkyNpcQuestionFocus.Loot) => "NpcLoot",
            nameof(SparkyNpcQuestionFocus.SpawnRegions) => "NpcSpawnRegions",
            nameof(SparkyItemQuestionFocus.AcquisitionOrigins) => "ItemOrigins",
            nameof(SparkyItemQuestionFocus.NpcLootSources) => "NpcLootSources",
            nameof(SparkyItemQuestionFocus.HighestNpcLoot) => "HighestNpcLoot",
            _ => null
        };
        if (effectiveFocus is not null)
            return effectiveFocus;

        if (answer.EffectiveIntent == nameof(SparkyIntent.StructuredExtension))
            return answer.EffectiveFocus switch
            {
                nameof(SparkyExtensionQuestionFocus.Effect) => "ExtensionEffect",
                nameof(SparkyExtensionQuestionFocus.Prerequisites) => "ExtensionPrerequisites",
                _ => "ExtensionDetails"
            };

        if (query.Contains("full", StringComparison.Ordinal) || query.Contains("all materials", StringComparison.Ordinal) ||
            query.Contains("raw materials", StringComparison.Ordinal) || query.Contains("recursive", StringComparison.Ordinal))
        {
            return "FullRecipe";
        }

        if (query.Contains("recipe", StringComparison.Ordinal) || query.Contains("materials", StringComparison.Ordinal) ||
            query.Contains("components", StringComparison.Ordinal))
        {
            return "Recipe";
        }

        if (query.Contains("ammo", StringComparison.Ordinal) || query.Contains("ammunition", StringComparison.Ordinal))
        {
            return "Ammo";
        }

        if (query.Contains("compatib", StringComparison.Ordinal) || query.Contains("fit", StringComparison.Ordinal))
        {
            return "Compatibility";
        }

        if (interpretation.NpcFocus is { } npcFocus)
            return npcFocus switch
            {
                SparkyNpcQuestionFocus.Stats => "NpcStats",
                SparkyNpcQuestionFocus.Loot => "NpcLoot",
                SparkyNpcQuestionFocus.SpawnRegions => "NpcSpawnRegions",
                _ => "General"
            };
        if (interpretation.ItemFocus is { } itemFocus)
            return itemFocus switch
            {
                SparkyItemQuestionFocus.AcquisitionOrigins => "ItemOrigins",
                SparkyItemQuestionFocus.NpcLootSources => "NpcLootSources",
                SparkyItemQuestionFocus.HighestNpcLoot => "HighestNpcLoot",
                _ => "General"
            };

        if (interpretation.Intent == SparkyIntent.StructuredRobot &&
            interpretation.RobotFocus == SparkyRobotQuestionFocus.Components)
            return "Components";
        if (interpretation.Intent == SparkyIntent.StructuredExtension)
            return interpretation.ExtensionFocus switch
            {
                SparkyExtensionQuestionFocus.Effect => "ExtensionEffect",
                SparkyExtensionQuestionFocus.Prerequisites => "ExtensionPrerequisites",
                _ => "ExtensionDetails"
            };
        return query.Contains("stat", StringComparison.Ordinal) || query.Contains("damage", StringComparison.Ordinal)
            ? "Stats"
            : "General";
    }
}
