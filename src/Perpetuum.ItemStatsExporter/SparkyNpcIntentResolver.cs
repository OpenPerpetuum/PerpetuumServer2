using System.Text.RegularExpressions;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyNpcIntentResolver
{
    private static readonly Regex ComparePattern = new(
        @"\b(?:compare|comparison|compared|versus|vs\.?|stronger|weaker|difference|differences|unterschied\w*|vergleich\w*|compar\w*|сравн\w*|разниц\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex StatsPattern = new(
        @"\b(?:stats?|statistics|attributes?|properties|characteristics|werte|eigenschaften|statistiken|estat[ií]sticas|atributos|характеристик\w*|статистик\w*|параметр\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LootPattern = new(
        @"\b(?:loot|drops?|drop|loot table|drop table|beute|fallenlassen|добыч\w*|дроп\w*|выпадает|роняет)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SpawnPattern = new(
        @"\b(?:where\s+(?:can\s+i\s+)?(?:find|locate)|where\s+(?:does|do)\s+.+?\s+spawn|spawn(?:s|ing)?\s+locations?|regions?|locations?|wo\s+(?:finde|spawnt)|где\s+(?:найти|спавн)|места\s+появления)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ItemOriginPattern = new(
        @"\b(?:where\s+(?:can\s+i\s+)?(?:get|obtain|find|acquire)|how\s+(?:can\s+i\s+)?(?:get|obtain|acquire)|sources?\s+for|origins?\s+of|wo\s+(?:bekomme|erhalte|finde)|где\s+(?:получить|достать|найти)|источник\w*\s+(?:для|получения)|где\s+(?:получить|добыть)|onde\s+(?:consigo|obtenho|encontro)|como\s+(?:consigo|obtenho))\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NpcLootSourcePattern = new(
        @"\b(?:which|what|who)\s+(?:npc|npcs|creature|creatures|unit|units)\s+(?:drops?|drop|has|have|carries|carry)|\b(?:npc|npcs)\s+(?:drops?|drop)\b|\bwhich\s+(?:npc|npcs)\s+(?:drops?|drop)\b|какой\s+(?:нпс|npc)\s+(?:роняет|дропает|содержит)|quais?\s+(?:npc|npcs)\s+(?:dropam|derrubam)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HighestLootPattern = new(
        @"\b(?:most|more|highest|largest|biggest|greatest|maximum|max)\b|больше\w*|максимальн\w*|больш\w*\s+количеств\w*|mais\s+(?:itens|quantidade)|am meisten|meisten",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MetricPattern = new(
        @"\b(?:armor|armour|shield|resistances?|damage|speed|accuracy|range|cpu|power\s*grid|powergrid|core|slots?)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HigherPattern = new(
        @"\b(?:higher|more|greater|faster|stronger|larger|higher)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LowerPattern = new(
        @"\b(?:lower|less|weaker|slower|smaller)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SparkyQuestionInterpretation Correct(
        string question,
        SparkyQuestionInterpretation interpretation,
        SparkyKnowledgeBundle bundle,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        string searchText = string.Join(' ', question, interpretation.EnglishSearchQuery);

        // The interpreter sometimes labels explicit NPC-drop questions unsupported. The
        // direct game-specific wording is strong enough to route through the local catalog.
        if (NpcLootSourcePattern.IsMatch(searchText))
        {
            return interpretation with
            {
                Intent = SparkyIntent.StructuredItem,
                ItemFocus = HighestLootPattern.IsMatch(searchText)
                    ? SparkyItemQuestionFocus.HighestNpcLoot
                    : SparkyItemQuestionFocus.NpcLootSources,
                NpcFocus = null,
                RobotFocus = null,
                CatalogFocus = null,
                Scope = SparkyConversationScope.Game
            };
        }

        if (interpretation.Scope == SparkyConversationScope.OutOfScope)
            return interpretation;

        IReadOnlyList<SparkyNpcRecord> mentionedNpcs = SparkyNpcLookup.FindMentionedNpcs(
            question,
            interpretation.EnglishSearchQuery,
            bundle,
            interpretation.LanguageId,
            knowledgeOverlays);

        if (mentionedNpcs.Count >= 2 && (interpretation.Comparison is { IsComparison: true } || ComparePattern.IsMatch(searchText)))
        {
            SparkyComparisonIntent? comparison = interpretation.Comparison;
            if (comparison is null)
            {
                string[] references = mentionedNpcs.Take(8)
                    .Select(npc => SparkyNpcLookup.GetDisplayName(npc, interpretation.LanguageId))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Cast<string>()
                    .ToArray();
                bool allSharedFields = StatsPattern.IsMatch(searchText) && !MetricPattern.IsMatch(searchText);
                string? metric = MetricPattern.Match(searchText) is { Success: true } match ? match.Value : null;
                comparison = new SparkyComparisonIntent(
                    IsComparison: true,
                    IsContextual: references.Any(reference => !question.Contains(reference, StringComparison.OrdinalIgnoreCase)),
                    SubjectReferences: references,
                    MetricPhrase: metric,
                    Direction: HigherPattern.IsMatch(searchText)
                        ? SparkyComparisonDirection.Higher
                        : LowerPattern.IsMatch(searchText)
                            ? SparkyComparisonDirection.Lower
                            : SparkyComparisonDirection.Unspecified,
                    CompareAllSharedFields: allSharedFields);
            }

            return interpretation with
            {
                Intent = SparkyIntent.StructuredNpc,
                NpcFocus = SparkyNpcQuestionFocus.CompareStats,
                RobotFocus = null,
                CatalogFocus = null,
                ItemFocus = null,
                Comparison = comparison,
                Scope = SparkyConversationScope.Game
            };
        }

        if (mentionedNpcs.Count > 0)
        {
            SparkyNpcQuestionFocus? focus = interpretation.NpcFocus;
            if (LootPattern.IsMatch(searchText))
                focus = SparkyNpcQuestionFocus.Loot;
            else if (SpawnPattern.IsMatch(searchText))
                focus = SparkyNpcQuestionFocus.SpawnRegions;
            else if (StatsPattern.IsMatch(searchText))
                focus = SparkyNpcQuestionFocus.Stats;
            else if (focus is null && interpretation.Intent == SparkyIntent.StructuredNpc)
                focus = SparkyNpcQuestionFocus.Stats;

            if (focus is not null)
            {
                return interpretation with
                {
                    Intent = SparkyIntent.StructuredNpc,
                    NpcFocus = focus,
                    ItemFocus = null,
                    RobotFocus = null,
                    CatalogFocus = null,
                    Scope = SparkyConversationScope.Game
                };
            }
        }

        if (ItemOriginPattern.IsMatch(searchText) &&
            interpretation.Intent is SparkyIntent.StructuredItem or SparkyIntent.StructuredRobot or SparkyIntent.MechanicsLore or SparkyIntent.Unsupported)
        {
            return interpretation with
            {
                Intent = SparkyIntent.StructuredItem,
                ItemFocus = SparkyItemQuestionFocus.AcquisitionOrigins,
                NpcFocus = null,
                RobotFocus = null,
                CatalogFocus = null,
                Scope = SparkyConversationScope.Game
            };
        }

        return interpretation;
    }
}
