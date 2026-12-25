namespace Perpetuum.ItemStatsExporter;

internal static class SparkyItemOriginResolver
{
    private const string CatalogScope = "Configured local-snapshot sources only: NPC and flock loot, assignments, artifacts, relics, intrusion SAP loot, training rewards, and item-shop offers. Current market listings and current availability are not indexed.";

    public static SparkyItemOriginLookupResult Resolve(
        string question,
        string? englishSearchQuery,
        SparkyKnowledgeBundle bundle,
        int languageId,
        string? contextItem,
        int? contextLanguageId,
        SparkyItemQuestionFocus focus,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        if (!Enum.IsDefined(focus) || !bundle.Languages.Any(language => language.LanguageId == languageId))
            return NotFound();

        ItemStatsLookupResponse itemLookup = ItemStatsLookup.Resolve(
            question, bundle, languageId, contextItem, contextLanguageId, englishSearchQuery,
            matchAliasWithinQuestion: true,
            knowledgeOverlays: knowledgeOverlays);
        if (itemLookup.Status == "ambiguous")
        {
            return new SparkyItemOriginLookupResult(
                "ambiguous",
                null,
                itemLookup.Candidates.Select(candidate => candidate.DisplayName)
                    .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray());
        }
        if (itemLookup.Status != "found" || itemLookup.Item is null)
            return NotFound();

        ItemStatsLookupAnswer selected = itemLookup.Item;
        string itemName = selected.DisplayName;
        if (string.IsNullOrWhiteSpace(itemName))
            return NotFound();

        string definitionName = selected.DefinitionName;
        var otherSources = new List<SparkyItemOriginFact>();
        foreach (SparkyAcquisitionSource source in bundle.AcquisitionSources)
        {
            foreach (SparkyAcquisitionEntry entry in source.Entries.Where(entry =>
                         string.Equals(entry.ItemDefinitionName, definitionName, StringComparison.OrdinalIgnoreCase)))
            {
                string? sourceName = SparkyNpcLookup.Translate(bundle, languageId, source.SourceNameKey) ??
                                     SparkyNpcLookup.Translate(bundle, languageId, source.SourceFallbackKey);
                string? location = SparkyNpcLookup.Translate(bundle, languageId, source.LocationKey);
                string? requirement = source.RequirementLabelKey is not null && source.RequirementValue is not null
                    ? FormatRequirement(bundle, languageId, source.RequirementLabelKey, source.RequirementValue)
                    : null;
                requirement = CombineRequirements(requirement, FormatRequirements(bundle, languageId, entry.RequirementParts));
                otherSources.Add(new SparkyItemOriginFact(
                    source.SourceKind, sourceName, location, requirement,
                    entry.MinimumQuantity, entry.MaximumQuantity, entry.Probability));
            }
        }

        var npcDropProfilesByDefinition = new Dictionary<string, (string NpcName, List<SparkyNpcDropProfileOriginFact> Profiles)>(StringComparer.OrdinalIgnoreCase);
        var lootTables = bundle.NpcLootTables.ToDictionary(table => table.TableId, StringComparer.Ordinal);
        foreach (SparkyNpcLootProfile profile in bundle.NpcLootProfiles)
        {
            SparkyNpcRecord? npc = bundle.Npcs.FirstOrDefault(candidate =>
                string.Equals(candidate.DefinitionName, profile.NpcDefinitionName, StringComparison.OrdinalIgnoreCase));
            string? npcName = npc is null ? null : SparkyNpcLookup.GetDisplayName(npc, languageId);
            if (string.IsNullOrWhiteSpace(npcName))
                continue;

            string[] regions = profile.SpawnRegions
                .SelectMany(region => region.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcSpawnRegionView? regionView)
                    ? new[] { regionView.ZoneName, regionView.PresenceName }
                    : [])
                .Where(region => !string.IsNullOrWhiteSpace(region))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(16)
                .ToArray();

            var matchingEntries = new[] { profile.NpcLootTableId, profile.FlockLootTableId }
                .Where(tableId => tableId is not null && lootTables.ContainsKey(tableId))
                .SelectMany(tableId =>
                {
                    SparkyNpcLootTable table = lootTables[tableId!];
                    return table.Entries
                        .Where(entry => string.Equals(entry.ItemDefinitionName, definitionName, StringComparison.OrdinalIgnoreCase))
                        .Select(entry => (Table: table, Entry: entry));
                })
                .ToArray();
            foreach (var matchingEntry in matchingEntries)
            {
                if (!npcDropProfilesByDefinition.TryGetValue(profile.NpcDefinitionName, out var npcDropGroup))
                    npcDropGroup = (npcName, []);

                npcDropGroup.Profiles.Add(new SparkyNpcDropProfileOriginFact(
                    regions,
                    matchingEntry.Entry.MinimumQuantity,
                    matchingEntry.Entry.MaximumQuantity,
                    matchingEntry.Entry.Probability,
                    matchingEntry.Table.Source == "npc" ? "NPC-specific" : "flock-wide",
                    regions.Length == 0,
                    false));
                npcDropProfilesByDefinition[profile.NpcDefinitionName] = npcDropGroup;
            }
        }

        List<SparkyNpcDropOriginFact> npcDrops = npcDropProfilesByDefinition
            .Select(group =>
            {
                SparkyNpcDropProfileOriginFact[] allProfiles = group.Value.Profiles
                    .GroupBy(profile => (profile.MinimumQuantity, profile.MaximumQuantity, profile.Probability, profile.LootSource))
                    .Select(variants =>
                    {
                        string[] allRegions = variants.SelectMany(profile => profile.ConfiguredRegions)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(region => region, StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        return new SparkyNpcDropProfileOriginFact(
                            allRegions.Take(4).ToArray(),
                            variants.Key.MinimumQuantity,
                            variants.Key.MaximumQuantity,
                            variants.Key.Probability,
                            variants.Key.LootSource,
                            variants.Any(profile => profile.HasUnresolvedConfiguredRegion),
                            allRegions.Length > 4 || variants.Any(profile => profile.HasAdditionalRegions));
                    })
                    .OrderByDescending(profile => profile.MaximumQuantity)
                    .ThenByDescending(profile => profile.Probability)
                    .ThenBy(profile => string.Join('|', profile.ConfiguredRegions), StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new SparkyNpcDropOriginFact(group.Value.NpcName, allProfiles.Take(2).ToArray(), allProfiles.Length > 2);
            })
            .ToList();

        if (focus == SparkyItemQuestionFocus.HighestNpcLoot)
        {
            npcDrops = npcDrops
                .OrderByDescending(drop => drop.Profiles.Max(profile => profile.MaximumQuantity))
                .ThenBy(drop => drop.NpcName, StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();
        }

        if (focus == SparkyItemQuestionFocus.NpcLootSources)
        {
            npcDrops = npcDrops.OrderBy(drop => drop.NpcName, StringComparer.OrdinalIgnoreCase)
                .Take(5).ToList();
        }

        if (focus != SparkyItemQuestionFocus.AcquisitionOrigins)
            otherSources.Clear();
        if (focus == SparkyItemQuestionFocus.NpcLootSources || focus == SparkyItemQuestionFocus.HighestNpcLoot)
            otherSources.Clear();

        return new SparkyItemOriginLookupResult("found", new SparkyItemOriginAnswerFacts(
            itemName,
            focus,
            otherSources.OrderBy(source => source.SourceKind, StringComparer.Ordinal)
                .ThenBy(source => source.SourceName, StringComparer.OrdinalIgnoreCase)
                .Take(60).ToArray(),
            npcDrops,
            CatalogScope), []);
    }

    private static SparkyItemOriginLookupResult NotFound() => new("not_found", null, []);

    private static string? CombineRequirements(string? sourceRequirement, string? entryRequirement)
    {
        if (string.IsNullOrWhiteSpace(sourceRequirement))
            return string.IsNullOrWhiteSpace(entryRequirement) ? null : entryRequirement;
        if (string.IsNullOrWhiteSpace(entryRequirement))
            return sourceRequirement;
        return $"{sourceRequirement}; {entryRequirement}";
    }

    private static string? FormatRequirement(SparkyKnowledgeBundle bundle, int languageId, string key, string value)
    {
        string? label = SparkyNpcLookup.Translate(bundle, languageId, key);
        return string.IsNullOrWhiteSpace(label) ? null : $"{label}: {value}";
    }

    private static string? FormatRequirements(
        SparkyKnowledgeBundle bundle,
        int languageId,
        IReadOnlyList<SparkyAcquisitionRequirementPart>? parts)
    {
        if (parts is null || parts.Count == 0)
            return null;
        var localized = new List<string>(parts.Count);
        foreach (SparkyAcquisitionRequirementPart part in parts)
        {
            string? label = SparkyNpcLookup.Translate(bundle, languageId, part.TranslationKey);
            if (string.IsNullOrWhiteSpace(label))
                return null;
            localized.Add($"{label}: {part.Value}");
        }
        return string.Join("; ", localized);
    }
}
