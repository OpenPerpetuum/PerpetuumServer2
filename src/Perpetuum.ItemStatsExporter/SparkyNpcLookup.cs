using System.Text.RegularExpressions;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyNpcLookup
{
    private static readonly Regex WordPattern = new("[\\p{L}\\p{N}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FollowUpPattern = new(
        @"\b(?:it|its|they|them|their|that|this|those|these|one|same|what\s+about)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SparkyNpcLookupResult Resolve(
        string question,
        string? englishSearchQuery,
        SparkyKnowledgeBundle bundle,
        int languageId,
        string? contextItem,
        SparkyNpcQuestionFocus focus,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        if (!Enum.IsDefined(focus) || !bundle.Languages.Any(language => language.LanguageId == languageId))
            return NotFound();

        string combinedText = string.Join(' ', question, englishSearchQuery);
        IReadOnlyList<SparkyNpcRecord> matches = FindMentionedNpcs(question, englishSearchQuery, bundle, languageId, knowledgeOverlays);
        if (matches.Count == 0 && FollowUpPattern.IsMatch(combinedText) &&
            TryResolveContextNpc(contextItem, bundle, languageId, out SparkyNpcRecord? contextNpc, knowledgeOverlays))
        {
            matches = [contextNpc!];
        }

        string[] candidates = matches
            .Select(npc => GetDisplayName(npc, languageId))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToArray();
        if (matches.Count > 1)
            return new SparkyNpcLookupResult("ambiguous", null, candidates);
        if (matches.Count != 1)
            return NotFound();

        SparkyNpcRecord selected = matches[0];
        if (!selected.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? view) ||
            string.IsNullOrWhiteSpace(view.DisplayName))
            return NotFound();

        SparkyNpcLootProfile[] profiles = bundle.NpcLootProfiles
            .Where(profile => string.Equals(profile.NpcDefinitionName, selected.DefinitionName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var lootTables = bundle.NpcLootTables.ToDictionary(table => table.TableId, StringComparer.Ordinal);
        var profileFacts = profiles.Select(profile =>
        {
            string[] regions = profile.SpawnRegions
                .SelectMany(region => region.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcSpawnRegionView? localized)
                    ? new[] { localized.ZoneName, localized.PresenceName }
                    : [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(16)
                .ToArray();
            var entries = new List<SparkyNpcLootEntryFact>();
            AddTable(profile.NpcLootTableId);
            AddTable(profile.FlockLootTableId);
            return new SparkyNpcLootProfileFact(
                profile.SpawnRegions.Any(region => region.IsInterzone),
                regions,
                entries);

            void AddTable(string? tableId)
            {
                if (tableId is null || !lootTables.TryGetValue(tableId, out SparkyNpcLootTable? table))
                    return;
                foreach (SparkyNpcLootEntry entry in table.Entries)
                {
                    string? displayName = Translate(bundle, languageId, entry.ItemDefinitionName);
                    if (string.IsNullOrWhiteSpace(displayName))
                        continue;
                    entries.Add(new SparkyNpcLootEntryFact(
                        displayName,
                        entry.MinimumQuantity,
                        entry.MaximumQuantity,
                        entry.Probability,
                        table.Source,
                        entry.Damaged,
                        entry.IsRepackaged));
                }
            }
        }).ToArray();

        string[] allRegions = profileFacts.SelectMany(profile => profile.ConfiguredRegions)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();
        var facts = new SparkyNpcAnswerFacts(
            view.DisplayName,
            focus,
            focus is SparkyNpcQuestionFocus.Stats or SparkyNpcQuestionFocus.CompareStats ? view.Stats : [],
            focus == SparkyNpcQuestionFocus.Loot ? profileFacts : [],
            focus == SparkyNpcQuestionFocus.SpawnRegions ? allRegions : []);
        return new SparkyNpcLookupResult("found", facts, []);
    }

    public static IReadOnlyList<SparkyNpcRecord> FindMentionedNpcs(
        string question,
        string? englishSearchQuery,
        SparkyKnowledgeBundle bundle,
        int languageId,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        string[] queries = new[] { question, englishSearchQuery }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Normalize(value!))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (queries.Length == 0)
            return [];

        return bundle.Npcs
            .Where(npc => GetAliases(npc, bundle, languageId, knowledgeOverlays).Any(alias => queries.Any(query => Occurs(query, Normalize(alias)))))
            .Take(10)
            .ToArray();
    }

    public static string? GetDisplayName(SparkyNpcRecord npc, int languageId)
    {
        if (npc.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? localized) &&
            !string.IsNullOrWhiteSpace(localized.DisplayName))
            return localized.DisplayName;
        return npc.LocalizedViews.TryGetValue(0, out SparkyLocalizedNpcView? english) ? english.DisplayName : null;
    }

    internal static string? Translate(SparkyKnowledgeBundle bundle, int languageId, string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;
        SparkySupportedLanguage? language = bundle.Languages.FirstOrDefault(candidate => candidate.LanguageId == languageId);
        return language is not null && language.Translations.TryGetValue(key, out string? value) ? value : null;
    }

    private static IEnumerable<string> GetAliases(
        SparkyNpcRecord npc,
        SparkyKnowledgeBundle bundle,
        int languageId,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        if (npc.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? localized) &&
            !string.IsNullOrWhiteSpace(localized.DisplayName))
            yield return localized.DisplayName;
        string? localizedNamedAlias = Translate(bundle, languageId, npc.DefinitionName + "_name");
        if (!string.IsNullOrWhiteSpace(localizedNamedAlias))
            yield return localizedNamedAlias;
        if (languageId != 0 && npc.LocalizedViews.TryGetValue(0, out SparkyLocalizedNpcView? english) &&
            !string.IsNullOrWhiteSpace(english.DisplayName))
            yield return english.DisplayName;
        if (languageId != 0)
        {
            string? englishNamedAlias = Translate(bundle, 0, npc.DefinitionName + "_name");
            if (!string.IsNullOrWhiteSpace(englishNamedAlias))
                yield return englishNamedAlias;
        }
        foreach (string alias in SparkyKnowledgeOverlayProjector.GetAliases(knowledgeOverlays, "npc", npc.DefinitionName, languageId))
            yield return alias;
    }

    private static bool TryResolveContextNpc(
        string? contextItem,
        SparkyKnowledgeBundle bundle,
        int languageId,
        out SparkyNpcRecord? npc,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        npc = null;
        if (string.IsNullOrWhiteSpace(contextItem))
            return false;
        string normalized = Normalize(contextItem);
        SparkyNpcRecord[] matches = bundle.Npcs
            .Where(candidate => GetAliases(candidate, bundle, languageId, knowledgeOverlays).Any(alias => Normalize(alias) == normalized))
            .Take(2)
            .ToArray();
        if (matches.Length != 1)
            return false;
        npc = matches[0];
        return true;
    }

    private static bool Occurs(string normalizedQuery, string normalizedAlias) =>
        normalizedAlias.Length > 0 && $" {normalizedQuery} ".Contains($" {normalizedAlias} ", StringComparison.Ordinal);

    private static string Normalize(string value) => string.Join(' ', WordPattern.Matches(value)
        .Select(match => match.Value.ToLowerInvariant()));

    private static SparkyNpcLookupResult NotFound() => new("not_found", null, []);
}
