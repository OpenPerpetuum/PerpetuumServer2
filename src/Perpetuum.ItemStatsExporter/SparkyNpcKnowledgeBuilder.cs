using Perpetuum.EntityFramework;
using Perpetuum.ExportedTypes;
using Perpetuum.Zones.NpcSystem;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyNpcKnowledgeExport(
    IReadOnlyList<SparkyNpcRecord> Npcs,
    int SkippedNpcCount,
    IReadOnlyList<string> Diagnostics);

internal sealed class SparkyNpcKnowledgeBuilder
{
    public SparkyNpcKnowledgeExport Build(
        IEntityDefaultReader defaults,
        SparkyDictionaryCatalog dictionaries,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)
    {
        var records = new List<SparkyNpcRecord>();
        var diagnostics = new List<string>();
        int skipped = 0;

        EntityDefault[] definitions = defaults.GetAll()
            .Where(definition => definition.CategoryFlags.IsCategory(CategoryFlags.cf_npc))
            .Where(definition => dictionaries.GetTranslation(0, definition.Name) is not null)
            .OrderBy(definition => dictionaries.GetTranslation(0, definition.Name), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (EntityDefault definition in definitions)
        {
            try
            {
                if (Entity.Factory.CreateWithRandomEID(definition) is not Npc npc || npc.Definition != definition.Definition)
                {
                    skipped++;
                    diagnostics.Add($"Skipped NPC '{definition.Name}' ({definition.Definition}): server entity construction did not produce an NPC.");
                    continue;
                }

                // Initialization runs server entity calculations, but no zone or population state is attached.
                npc.Initialize();
                IDictionary<string, object> properties = npc.BuildPropertiesDictionary();
                IReadOnlyDictionary<int, SparkyLocalizedNpcView> localizedViews = dictionaries.Languages.ToDictionary(
                    language => language.LanguageId,
                    language => BuildLocalizedView(npc, definition, properties, dictionaries, language, metadata));
                records.Add(new SparkyNpcRecord(definition.Name, localizedViews));
            }
            catch (Exception exception)
            {
                skipped++;
                Exception rootCause = exception;
                while (rootCause.InnerException is not null)
                    rootCause = rootCause.InnerException;
                diagnostics.Add($"Skipped NPC '{definition.Name}' ({definition.Definition}): {exception.GetType().Name}; " +
                                $"root cause {rootCause.GetType().Name}: {rootCause.Message}");
            }
        }

        return new SparkyNpcKnowledgeExport(records, skipped, diagnostics);
    }

    private static SparkyLocalizedNpcView BuildLocalizedView(
        Npc npc,
        EntityDefault definition,
        IDictionary<string, object> properties,
        SparkyDictionaryCatalog dictionaries,
        SparkyDictionaryLanguage language,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)
    {
        string? displayName = dictionaries.GetTranslation(language.LanguageId, definition.Name);
        if (displayName is null)
            return new SparkyLocalizedNpcView(null, []);

        IReadOnlyList<AnswerStat> stats = Program.ReadStats(properties, language.Translations, metadata)
            .Select(stat => Program.BuildAnswerStat(stat, language.Translations, language.LanguageId))
            .Where(stat => stat is not null)
            .Cast<AnswerStat>()
            .ToArray();
        return new SparkyLocalizedNpcView(displayName, stats);
    }
}
