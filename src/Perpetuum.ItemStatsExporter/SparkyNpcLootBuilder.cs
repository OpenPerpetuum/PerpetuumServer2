using Perpetuum.EntityFramework;
using Perpetuum.Services.Looting;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyNpcLootExport(
    IReadOnlyList<SparkyNpcLootTable> Tables,
    IReadOnlyList<SparkyNpcLootProfile> Profiles,
    IReadOnlyList<string> Diagnostics);

internal sealed class SparkyNpcLootBuilder
{
    public SparkyNpcLootExport Build(
        ILootService loot,
        IEntityDefaultReader defaults,
        SparkyDictionaryCatalog dictionaries,
        IReadOnlyList<SparkyNpcRecord> npcs,
        IReadOnlyDictionary<int, IReadOnlyList<SparkyNpcSpawnRegion>> spawnRegions,
        IReadOnlyList<SparkyNpcFlockConfiguration> flocks)
    {
        var diagnostics = new HashSet<string>(StringComparer.Ordinal);
        var profiles = new List<SparkyNpcLootProfile>();
        var tables = new Dictionary<string, SparkyNpcLootTable>(StringComparer.Ordinal);
        var definitionsById = defaults.GetAll().ToDictionary(definition => definition.Definition);
        var definitionsByName = definitionsById.Values.ToDictionary(definition => definition.Name, StringComparer.OrdinalIgnoreCase);
        var npcDefinitions = npcs
            .Select(npc => definitionsByName.TryGetValue(npc.DefinitionName, out EntityDefault? definition) ? definition : null)
            .Where(definition => definition is not null)
            .Cast<EntityDefault>()
            .ToArray();

        foreach (EntityDefault npc in npcDefinitions)
        {
            string npcTableId = $"npc-{npc.Definition}";
            SparkyNpcLootEntry[] npcEntries = CreateEntries(loot.GetNpcLootInfos(npc.Definition), "npc").ToArray();
            if (npcEntries.Length > 0)
                tables.TryAdd(npcTableId, new SparkyNpcLootTable(npcTableId, "npc", npcEntries));

            SparkyNpcFlockConfiguration[] configuredFlocks = flocks
                .Where(flock => flock.DefinitionId == npc.Definition)
                .OrderBy(flock => flock.FlockId)
                .ToArray();
            bool hasConfiguredProfile = false;

            foreach (SparkyNpcFlockConfiguration flock in configuredFlocks)
            {
                string flockTableId = $"flock-{flock.FlockId}";
                if (!tables.ContainsKey(flockTableId))
                {
                    SparkyNpcLootEntry[] flockEntries = CreateEntries(loot.GetFlockLootInfos(flock.FlockId), "flock").ToArray();
                    if (flockEntries.Length > 0)
                        tables.Add(flockTableId, new SparkyNpcLootTable(flockTableId, "flock", flockEntries));
                }

                spawnRegions.TryGetValue(flock.PresenceId, out IReadOnlyList<SparkyNpcSpawnRegion>? regions);
                profiles.Add(new SparkyNpcLootProfile(
                    $"flock-{flock.FlockId}-{npc.Definition}",
                    npc.Name,
                    tables.ContainsKey(npcTableId) ? npcTableId : null,
                    tables.ContainsKey(flockTableId) ? flockTableId : null,
                    regions ?? []));
                hasConfiguredProfile = true;
            }

            if (!hasConfiguredProfile && tables.ContainsKey(npcTableId))
            {
                profiles.Add(new SparkyNpcLootProfile(
                    npcTableId,
                    npc.Name,
                    npcTableId,
                    null,
                    []));
            }
        }

        return new SparkyNpcLootExport(tables.Values.OrderBy(table => table.TableId, StringComparer.Ordinal).ToArray(), profiles, diagnostics.ToArray());

        IEnumerable<SparkyNpcLootEntry> CreateEntries(IEnumerable<LootGeneratorItemInfo> lootInfos, string source)
        {
            foreach (LootGeneratorItemInfo info in lootInfos)
            {
                EntityDefault item = info.item.EntityDefault;
                if (string.IsNullOrWhiteSpace(item.Name) || info.item.MinQty < 0 || info.item.MaxQty < info.item.MinQty ||
                    !double.IsFinite(info.probability) || info.probability is < 0 or > 1)
                {
                    diagnostics.Add($"Omitted invalid {source} loot record for definition {info.item.Definition}: " +
                                    $"min={info.item.MinQty}, max={info.item.MaxQty}, probability={info.probability:R}.");
                    continue;
                }

                if (!dictionaries.Languages.Any(language => dictionaries.GetTranslation(language.LanguageId, item.Name) is not null))
                {
                    diagnostics.Add($"Omitted untranslated {source} loot item '{item.Name}' in all supported languages.");
                    continue;
                }

                yield return new SparkyNpcLootEntry(
                    item.Name,
                    info.item.MinQty,
                    info.item.MaxQty,
                    info.probability,
                    info.damaged,
                    info.item.IsRepackaged);
            }
        }
    }
}
