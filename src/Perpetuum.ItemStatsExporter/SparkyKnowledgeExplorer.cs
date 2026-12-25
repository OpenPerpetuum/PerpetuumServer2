using System.Globalization;
using System.Text.Json.Serialization;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyKnowledgeRecordSummary(
    string RecordKind,
    string CanonicalKey,
    int? LanguageId,
    string DisplayName,
    string Source,
    string Editability,
    [property: JsonPropertyName("sourceId")] string? SourceId = null);

internal sealed record SparkyKnowledgeField(string Name, IReadOnlyList<string> Values);

internal sealed record SparkyKnowledgeRecordDetail(
    string RecordKind,
    string CanonicalKey,
    int? LanguageId,
    string DisplayName,
    string Source,
    string Editability,
    IReadOnlyList<SparkyKnowledgeField> Fields,
    string? Text = null,
    string? Provenance = null,
    [property: JsonPropertyName("sourceId")] string? SourceId = null);

internal sealed record SparkyKnowledgePage(
    string RecordKind,
    string? Query,
    int? LanguageId,
    int Offset,
    int Limit,
    int Total,
    IReadOnlyList<SparkyKnowledgeRecordSummary> Records);

internal static class SparkyKnowledgeExplorer
{
    public const int MaximumQueryCharacters = 128;
    public const int MaximumPageSize = 50;
    public const int MaximumOffset = 5000;

    private static readonly HashSet<string> RecordKinds = new(StringComparer.Ordinal)
    {
        "all", "item", "recipe", "robot", "robotModule", "npc", "npcLoot", "acquisitionSource", "passage", "dictionary"
    };

    public static bool IsAllowedRecordKind(string recordKind) => RecordKinds.Contains(recordKind);

    public static SparkyKnowledgePage Search(
        SparkyKnowledgeBundle bundle,
        string? query,
        string? recordKind,
        int? languageId,
        int offset,
        int limit)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        string kind = string.IsNullOrWhiteSpace(recordKind) ? "all" : recordKind;
        if (!RecordKinds.Contains(kind))
            throw new InvalidDataException("The knowledge record kind is unsupported.");
        if (query?.Length > MaximumQueryCharacters)
            throw new InvalidDataException($"Knowledge search query may contain at most {MaximumQueryCharacters} characters.");
        if (limit is < 1 or > MaximumPageSize || offset is < 0 or > MaximumOffset)
            throw new InvalidDataException($"Knowledge page size must be 1–{MaximumPageSize} and offset 0–{MaximumOffset}.");
        if (languageId is int id && !bundle.Languages.Any(language => language.LanguageId == id))
            throw new InvalidDataException("Knowledge language is not present in the selected bundle.");

        string needle = Normalize(query ?? string.Empty);
        var records = Enumerate(bundle, kind, languageId)
            .Where(record => needle.Length == 0 || Normalize(string.Join(' ', record.DisplayName, record.CanonicalKey, record.Source)).Contains(needle, StringComparison.Ordinal) ||
                             Normalize(SearchText(bundle, record)).Contains(needle, StringComparison.Ordinal))
            .OrderBy(record => record.RecordKind, StringComparer.Ordinal)
            .ThenBy(record => record.CanonicalKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(record => record.LanguageId)
            .ToArray();
        return new SparkyKnowledgePage(kind, string.IsNullOrWhiteSpace(query) ? null : query.Trim(), languageId,
            offset, limit, records.Length, records.Skip(offset).Take(limit).ToArray());
    }

    public static SparkyKnowledgeRecordDetail? GetRecord(
        SparkyKnowledgeBundle bundle,
        string recordKind,
        string canonicalKey,
        int? languageId)
    {
        if (bundle is null || !RecordKinds.Contains(recordKind) || recordKind == "all" || string.IsNullOrWhiteSpace(canonicalKey) ||
            canonicalKey.Length > 256 || (languageId is int id && !bundle.Languages.Any(language => language.LanguageId == id)))
            return null;
        int? selectedLanguage = languageId ?? (bundle.Languages.Any(language => language.LanguageId == 0) ? 0 : null);
        return Enumerate(bundle, recordKind, selectedLanguage)
            .Where(record => string.Equals(record.CanonicalKey, canonicalKey, StringComparison.Ordinal))
            .Select(record => ProjectDetail(bundle, record))
            .FirstOrDefault();
    }

    private static IEnumerable<SparkyKnowledgeRecordSummary> Enumerate(
        SparkyKnowledgeBundle bundle,
        string selectedKind,
        int? selectedLanguage)
    {
        int[] languages = selectedLanguage is int id
            ? [id]
            : bundle.Languages.Select(language => language.LanguageId).ToArray();
        foreach (int languageId in languages)
        {
            if (selectedKind is "all" or "item") foreach (WeaponItem item in bundle.Items)
            {
                string? display = item.LocalizedViews.TryGetValue(languageId, out var localized) && localized.HasLocalizedDisplayName
                    ? localized.DisplayName : item.DisplayName;
                if (display is not null)
                    yield return Make("item", item.DefinitionName, languageId, display, "generated item catalog", "Refresh the local knowledge bundle from the game database.");
            }
            if (selectedKind is "all" or "recipe") foreach (ProductionRecipe recipe in bundle.ProductionRecipes)
            {
                string display = recipe.LocalizedViews.TryGetValue(languageId, out var localized) && !string.IsNullOrWhiteSpace(localized.DisplayName)
                    ? localized.DisplayName! : recipe.DisplayName ?? recipe.DefinitionName;
                yield return Make("recipe", recipe.DefinitionName, languageId, display, "generated recipe catalog", "Refresh the local knowledge bundle from the game database.");
            }
            if (selectedKind is "all" or "robot") foreach (SparkyRobotRecord robot in bundle.Robots)
            {
                string display = robot.LocalizedViews.TryGetValue(languageId, out var localized) && !string.IsNullOrWhiteSpace(localized.DisplayName)
                    ? localized.DisplayName! : robot.DefinitionName;
                yield return Make("robot", robot.DefinitionName, languageId, display, "assembled robot catalog", "Refresh the local knowledge bundle from the game database and server runtime.");
            }
            if (selectedKind is "all" or "robotModule") foreach (SparkyRobotModuleRecord module in bundle.RobotModules)
            {
                string display = module.LocalizedViews.TryGetValue(languageId, out var localized) && !string.IsNullOrWhiteSpace(localized.DisplayName)
                    ? localized.DisplayName! : module.DefinitionName;
                yield return Make("robotModule", module.DefinitionName, languageId, display, "generated module catalog", "Refresh the local knowledge bundle from the game database.");
            }
            if (selectedKind is "all" or "npc" or "npcLoot") foreach (SparkyNpcRecord npc in bundle.Npcs)
            {
                string display = npc.LocalizedViews.TryGetValue(languageId, out var localized) && !string.IsNullOrWhiteSpace(localized.DisplayName)
                    ? localized.DisplayName! : npc.DefinitionName;
                if (selectedKind is "all" or "npc")
                    yield return Make("npc", npc.DefinitionName, languageId, display, "generated NPC catalog", "Refresh the local knowledge bundle from the game database and server runtime.");
                if ((selectedKind is "all" or "npcLoot") && bundle.NpcLootProfiles.Any(profile => profile.NpcDefinitionName == npc.DefinitionName))
                    yield return Make("npcLoot", npc.DefinitionName, languageId, $"{display} loot and spawn data", "generated NPC loot and spawn catalog", "Refresh the local knowledge bundle from the game database and server runtime.");
            }
            if (selectedKind is "all" or "acquisitionSource") foreach (SparkyAcquisitionSource source in bundle.AcquisitionSources)
            {
                string display = Translate(bundle, languageId, source.SourceNameKey) ??
                                 Translate(bundle, languageId, source.SourceFallbackKey) ?? source.SourceId;
                yield return Make("acquisitionSource", source.SourceId, languageId, display, "generated acquisition catalog", "Refresh the local knowledge bundle from the game database.");
            }
            if (selectedKind is "all" or "passage") foreach (var (passage, passageIndex) in bundle.KnowledgePassages
                         .Select((passage, index) => (passage, index))
                         .Where(pair => selectedLanguage is not null
                             ? pair.passage.LanguageId is null or 0 || pair.passage.LanguageId == languageId
                             : pair.passage.LanguageId == languageId || pair.passage.LanguageId is null && languageId == languages[0]))
            {
                string canonicalKey = PassageCanonicalKey(passage, passageIndex);
                yield return Make("passage", canonicalKey, languageId, $"{passage.SourceId} · passage {passageIndex + 1}",
                    passage.Authority ?? "curated knowledge source", "Edit the authoritative source, then rebuild the knowledge bundle.", passage.SourceId);
            }
            if ((selectedKind is "all" or "dictionary") && bundle.Languages.FirstOrDefault(language => language.LanguageId == languageId) is { } language)
            {
                foreach (var translation in language.Translations)
                    yield return Make("dictionary", translation.Key, languageId, translation.Value, "custom dictionary", "Edit customDictionary/<language>.json, then rebuild the knowledge bundle.");
            }
        }

        static SparkyKnowledgeRecordSummary Make(string kind, string key, int? language, string name, string source, string editability, string? sourceId = null) =>
            new(kind, key, language, name, source, editability, sourceId);
    }

    private static string SearchText(SparkyKnowledgeBundle bundle, SparkyKnowledgeRecordSummary summary)
    {
        int languageId = summary.LanguageId ?? 0;
        return summary.RecordKind switch
        {
            "item" => bundle.Items.FirstOrDefault(item => item.DefinitionName == summary.CanonicalKey) is { } item
                ? string.Join(' ', item.DefinitionName, item.DisplayName, item.LocalizedViews.GetValueOrDefault(languageId)?.AnswerView.Stats.Select(stat => stat.Label))
                : string.Empty,
            "recipe" => bundle.ProductionRecipes.FirstOrDefault(recipe => recipe.DefinitionName == summary.CanonicalKey) is { } recipe
                ? string.Join(' ', recipe.DefinitionName, recipe.Components.Select(component => component.DefinitionName), recipe.LocalizedViews.GetValueOrDefault(languageId)?.AnswerView?.Components.Select(component => component.DisplayName))
                : string.Empty,
            "robot" => bundle.Robots.FirstOrDefault(robot => robot.DefinitionName == summary.CanonicalKey) is { } robot
                ? string.Join(' ', robot.DefinitionName, robot.ComponentDefinitionNames, robot.LocalizedViews.GetValueOrDefault(languageId)?.Components.Select(component => component.DisplayName))
                : string.Empty,
            "robotModule" => summary.CanonicalKey,
            "npc" or "npcLoot" => summary.CanonicalKey,
            "acquisitionSource" => bundle.AcquisitionSources.FirstOrDefault(source => source.SourceId == summary.CanonicalKey) is { } source
                ? string.Join(' ', source.SourceId, source.Entries.Select(entry => entry.ItemDefinitionName), Translate(bundle, languageId, source.LocationKey))
                : string.Empty,
            "passage" => FindPassage(bundle, summary)?.Text ?? string.Empty,
            "dictionary" => bundle.Languages.FirstOrDefault(language => language.LanguageId == languageId)?.Translations.GetValueOrDefault(summary.CanonicalKey) ?? string.Empty,
            _ => string.Empty
        };
    }

    private static SparkyKnowledgeRecordDetail ProjectDetail(SparkyKnowledgeBundle bundle, SparkyKnowledgeRecordSummary summary)
    {
        int languageId = summary.LanguageId ?? 0;
        var fields = new List<SparkyKnowledgeField>();
        string? text = null;
        string? provenance = null;
        switch (summary.RecordKind)
        {
            case "item":
                if (bundle.Items.FirstOrDefault(item => item.DefinitionName == summary.CanonicalKey) is { } item)
                {
                    Add(fields, "Definition", item.DefinitionName);
                    AddTier(fields, item.TierMetadata);
                    if (item.LocalizedViews.GetValueOrDefault(languageId) is { } view)
                    {
                        AddStats(fields, "Stats", view.AnswerView.Stats);
                        Add(fields, "Ammunition", view.AnswerView.AmmoVariants.Select(ammo => ammo.DisplayName));
                    }
                }
                break;
            case "recipe":
                if (bundle.ProductionRecipes.FirstOrDefault(recipe => recipe.DefinitionName == summary.CanonicalKey) is { } recipe)
                {
                    Add(fields, "Definition", recipe.DefinitionName);
                    AddTier(fields, recipe.TierMetadata);
                    Add(fields, "Components", recipe.LocalizedViews.GetValueOrDefault(languageId)?.AnswerView?.Components.Select(component => $"{component.DisplayName}: {component.Amount}"));
                    Add(fields, "Full materials", recipe.LocalizedViews.GetValueOrDefault(languageId)?.FullMaterialsAnswerView?.Materials.Select(component => $"{component.DisplayName}: {component.Amount}"));
                }
                break;
            case "robot":
                if (bundle.Robots.FirstOrDefault(robot => robot.DefinitionName == summary.CanonicalKey) is { } robot)
                {
                    Add(fields, "Definition", robot.DefinitionName);
                    AddTier(fields, robot.TierMetadata);
                    if (robot.LocalizedViews.GetValueOrDefault(languageId) is { } view)
                    {
                        AddStats(fields, "Assembled stats", view.AssembledStats);
                        Add(fields, "Components", view.Components.Select(component => $"{component.DisplayName} ({component.SlotCount} slots)"));
                        Add(fields, "Chassis bonuses", view.ChassisBonuses.Select(bonus => $"{bonus.ExtensionName}: {bonus.Value} {bonus.Unit}"));
                    }
                }
                break;
            case "robotModule":
                if (bundle.RobotModules.FirstOrDefault(module => module.DefinitionName == summary.CanonicalKey) is { } module)
                {
                    Add(fields, "Definition", module.DefinitionName);
                    AddTier(fields, module.TierMetadata);
                    AddStats(fields, "CPU and power grid", module.LocalizedViews.GetValueOrDefault(languageId)?.CpuAndPowerGridStats ?? []);
                    Add(fields, "Unique category limit", module.LocalizedViews.GetValueOrDefault(languageId)?.UniqueCategoryLimit.ToString());
                }
                break;
            case "npc":
                if (bundle.Npcs.FirstOrDefault(npc => npc.DefinitionName == summary.CanonicalKey) is { } npc)
                {
                    Add(fields, "Definition", npc.DefinitionName);
                    AddStats(fields, "Stats", npc.LocalizedViews.GetValueOrDefault(languageId)?.Stats ?? []);
                }
                break;
            case "npcLoot":
                AddNpcLootFields(bundle, summary.CanonicalKey, languageId, fields);
                break;
            case "acquisitionSource":
                if (bundle.AcquisitionSources.FirstOrDefault(source => source.SourceId == summary.CanonicalKey) is { } source)
                {
                    Add(fields, "Source kind", source.SourceKind);
                    Add(fields, "Location", Translate(bundle, languageId, source.LocationKey));
                    Add(fields, "Requirement", source.RequirementValue);
                    Add(fields, "Items", source.Entries.Select(entry => $"{Translate(bundle, languageId, entry.ItemDefinitionName) ?? entry.ItemDefinitionName}: {entry.MinimumQuantity}–{entry.MaximumQuantity}"));
                }
                break;
            case "passage":
                if (FindPassage(bundle, summary) is { } passage)
                {
                    Add(fields, "Category", passage.SourceCategory);
                    Add(fields, "Revision", passage.SourceRevision);
                    Add(fields, "SHA-256", passage.Sha256);
                    Add(fields, "Language", passage.LanguageId?.ToString(CultureInfo.InvariantCulture) ?? "language neutral");
                    Add(fields, "Source ID", passage.SourceId);
                    text = passage.Text;
                    provenance = bundle.Manifest.KnowledgeAttributions?.FirstOrDefault(attribution => attribution.SourceId == passage.SourceId)?.RelativePath;
                }
                break;
            case "dictionary":
                Add(fields, "Dictionary key", summary.CanonicalKey);
                text = bundle.Languages.FirstOrDefault(language => language.LanguageId == languageId)?.Translations.GetValueOrDefault(summary.CanonicalKey);
                break;
        }
        return new SparkyKnowledgeRecordDetail(summary.RecordKind, summary.CanonicalKey, summary.LanguageId,
            summary.DisplayName, summary.Source, summary.Editability, fields, text, provenance, summary.SourceId);
    }

    private static SparkyKnowledgePassage? FindPassage(SparkyKnowledgeBundle bundle, SparkyKnowledgeRecordSummary summary)
    {
        foreach (var (passage, index) in bundle.KnowledgePassages.Select((passage, index) => (passage, index)))
            if (passage.SourceId == summary.SourceId && PassageCanonicalKey(passage, index) == summary.CanonicalKey)
                return passage;
        return null;
    }

    private static string PassageCanonicalKey(SparkyKnowledgePassage passage, int index)
    {
        string language = passage.LanguageId?.ToString(CultureInfo.InvariantCulture) ?? "neutral";
        return $"{passage.SourceId}#L{language}#P{index:D4}#{passage.Sha256}";
    }

    private static void AddNpcLootFields(SparkyKnowledgeBundle bundle, string definitionName, int languageId, List<SparkyKnowledgeField> fields)
    {
        var tables = bundle.NpcLootTables.ToDictionary(table => table.TableId, StringComparer.Ordinal);
        var profiles = bundle.NpcLootProfiles.Where(profile => profile.NpcDefinitionName == definitionName).ToArray();
        Add(fields, "Spawn regions", profiles.SelectMany(profile => profile.SpawnRegions).SelectMany(region =>
            region.LocalizedViews.TryGetValue(languageId, out var view) ? new[] { view.ZoneName, view.PresenceName } : [])
            .Where(name => !string.IsNullOrWhiteSpace(name)));
        var drops = new List<string>();
        foreach (var profile in profiles)
        foreach (string? id in new[] { profile.NpcLootTableId, profile.FlockLootTableId })
            if (id is not null && tables.TryGetValue(id, out var table))
                drops.AddRange(table.Entries.Select(entry =>
                    $"{Translate(bundle, languageId, entry.ItemDefinitionName) ?? entry.ItemDefinitionName}: {entry.MinimumQuantity}–{entry.MaximumQuantity} ({entry.Probability.ToString("P", CultureInfo.InvariantCulture)})"));
        Add(fields, "Loot", drops);
    }

    private static void AddTier(List<SparkyKnowledgeField> fields, SparkyEntityTierMetadata? metadata)
    {
        if (metadata is not null)
            Add(fields, "Tier metadata", $"type {metadata.TierType?.ToString(CultureInfo.InvariantCulture) ?? "null"}, level {metadata.TierLevel?.ToString(CultureInfo.InvariantCulture) ?? "null"}");
    }

    private static void AddStats(List<SparkyKnowledgeField> fields, string name, IEnumerable<AnswerStat> stats) =>
        Add(fields, name, stats.Select(stat => $"{stat.Label}: {stat.Value}{(string.IsNullOrWhiteSpace(stat.Unit) ? string.Empty : " " + stat.Unit)}"));

    private static void Add(List<SparkyKnowledgeField> fields, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) fields.Add(new(name, [value]));
    }

    private static void Add(List<SparkyKnowledgeField> fields, string name, IEnumerable<string?>? values)
    {
        string[] present = values?.Where(value => !string.IsNullOrWhiteSpace(value)).Cast<string>().Take(500).ToArray() ?? [];
        if (present.Length > 0) fields.Add(new(name, present));
    }

    private static string? Translate(SparkyKnowledgeBundle bundle, int languageId, string? key) =>
        key is not null && bundle.Languages.FirstOrDefault(language => language.LanguageId == languageId)?.Translations.TryGetValue(key, out string? value) == true
            ? value : null;

    private static string Normalize(string value) => string.Join(' ', value.Trim().ToLowerInvariant()
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
