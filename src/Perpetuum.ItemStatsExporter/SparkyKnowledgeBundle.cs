using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Perpetuum;
using Perpetuum.Services.Sparky;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyKnowledgeBundle(
    int SchemaVersion,
    SparkyBundleManifest Manifest,
    IReadOnlyList<SparkySupportedLanguage> Languages,
    IReadOnlyList<WeaponItem> Items,
    IReadOnlyList<ProductionRecipe> ProductionRecipes,
    IReadOnlyList<SparkyKnowledgePassage> KnowledgePassages,
    SparkySearchIndex SearchIndex)
{
    public const int CurrentSchemaVersion = 7;

    public IReadOnlyList<SparkyRobotRecord> Robots { get; init; } = [];
    public IReadOnlyList<SparkyRobotModuleRecord> RobotModules { get; init; } = [];
    public IReadOnlyList<SparkyNpcRecord> Npcs { get; init; } = [];
    public IReadOnlyList<SparkyNpcLootTable> NpcLootTables { get; init; } = [];
    public IReadOnlyList<SparkyNpcLootProfile> NpcLootProfiles { get; init; } = [];
    public IReadOnlyList<SparkyAcquisitionSource> AcquisitionSources { get; init; } = [];
    public IReadOnlyList<SparkyExtensionRecord>? Extensions { get; init; }
    public int SkippedRobotCount { get; init; }
    public int SkippedNpcCount { get; init; }
    public int SkippedExtensionCount { get; init; }
    public SparkyEntityResolutionRules? EntityResolutionRules { get; init; }
}

internal sealed record SparkyBundleManifest(
    string BundleVersion,
    string GameContentRevision,
    DateTimeOffset BuiltAtUtc,
    IReadOnlyDictionary<int, string> DictionaryHashes,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<SparkyKnowledgeAttribution>? KnowledgeAttributions = null,
    IReadOnlyList<SparkyKnowledgeLicenseNotice>? KnowledgeLicenseNotices = null);

internal sealed record SparkyKnowledgeAttribution(
    string SourceId,
    string RepositoryId,
    string RelativePath,
    string LicenseId,
    string AttributionText,
    string? RepositoryRevision);

internal sealed record SparkyKnowledgeLicenseNotice(string LicenseId, string Text);

internal sealed record SparkySupportedLanguage(
    int LanguageId,
    string DisplayName,
    string DictionaryHash,
    IReadOnlyDictionary<string, string> Translations);

internal sealed record SparkyKnowledgePassage(
    string SourceId,
    string SourceCategory,
    string SourceRevision,
    string Sha256,
    string Text,
    int? LanguageId = null,
    string? Authority = null);

internal sealed record SparkySearchIndex(
    IReadOnlyDictionary<string, IReadOnlyList<int>> TokenToPassageIndexes,
    IReadOnlyList<SparkyAliasAmbiguity> AmbiguousAliases);

internal sealed record SparkyAliasAmbiguity(int LanguageId, string Alias, IReadOnlyList<string> Definitions);

internal static class SparkyKnowledgeIndexLimits
{
    public const int MaxPassageCharacters = 1600;
}

internal sealed class SparkyLocalizedItemView
{
    public string? DisplayName { get; init; }
    public bool HasLocalizedDisplayName { get; init; }
    public ItemAnswerView AnswerView { get; init; } = new();
}

internal sealed class SparkyLocalizedRecipeView
{
    public string? DisplayName { get; init; }
    public bool HasCompleteTranslations { get; init; }
    public ProductionRecipeAnswerView? AnswerView { get; init; }
    public FullMaterialsAnswerView? FullMaterialsAnswerView { get; init; }
}

internal sealed record SparkyNpcRecord(
    string DefinitionName,
    IReadOnlyDictionary<int, SparkyLocalizedNpcView> LocalizedViews);

internal sealed record SparkyLocalizedNpcView(string? DisplayName, IReadOnlyList<AnswerStat> Stats);

internal sealed record SparkyNpcLootProfile(
    string ProfileId,
    string NpcDefinitionName,
    string? NpcLootTableId,
    string? FlockLootTableId,
    IReadOnlyList<SparkyNpcSpawnRegion> SpawnRegions);

internal sealed record SparkyNpcLootTable(
    string TableId,
    string Source,
    IReadOnlyList<SparkyNpcLootEntry> Entries);

internal sealed record SparkyNpcSpawnRegion(
    bool IsInterzone,
    IReadOnlyDictionary<int, SparkyLocalizedNpcSpawnRegionView> LocalizedViews);

internal sealed record SparkyLocalizedNpcSpawnRegionView(string? ZoneName, string? PresenceName);

internal sealed record SparkyNpcLootEntry(
    string ItemDefinitionName,
    int MinimumQuantity,
    int MaximumQuantity,
    double Probability,
    bool Damaged,
    bool IsRepackaged);

internal sealed record SparkyAcquisitionSource(
    string SourceId,
    string SourceKind,
    string? SourceNameKey,
    string? SourceFallbackKey,
    string? LocationKey,
    string? RequirementLabelKey,
    string? RequirementValue,
    IReadOnlyList<SparkyAcquisitionEntry> Entries);

internal sealed record SparkyAcquisitionEntry(
    string ItemDefinitionName,
    int MinimumQuantity,
    int MaximumQuantity,
    double? Probability,
    IReadOnlyList<SparkyAcquisitionRequirementPart>? RequirementParts = null);

internal sealed record SparkyAcquisitionRequirementPart(string TranslationKey, string Value);

internal static class SparkyKnowledgeBundleValidator
{
    public static void Validate(SparkyKnowledgeBundle bundle)
    {
        if (bundle.SchemaVersion is < 1 or > SparkyKnowledgeBundle.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported Sparky bundle schema version {bundle.SchemaVersion}.");
        }

        if (bundle.Manifest is null ||
            string.IsNullOrWhiteSpace(bundle.Manifest.BundleVersion) ||
            string.IsNullOrWhiteSpace(bundle.Manifest.GameContentRevision) ||
            bundle.Manifest.BuiltAtUtc == default ||
            bundle.Manifest.DictionaryHashes is null ||
            bundle.Manifest.SourceHashes is null || bundle.Manifest.SourceHashes.Count == 0 ||
            bundle.Manifest.SourceHashes.Any(entry =>
                string.IsNullOrWhiteSpace(entry.Key) ||
                entry.Value is null ||
                entry.Value.Length is not (40 or 64) ||
                !entry.Value.All(Uri.IsHexDigit)))
        {
            throw new InvalidDataException("The Sparky bundle manifest is incomplete.");
        }

        if (bundle.SchemaVersion >= 4)
        {
            if (bundle.EntityResolutionRules is null ||
                !bundle.Manifest.SourceHashes.TryGetValue("sparkyEntityResolutionRules", out string? rulesHash) ||
                rulesHash.Length != 64)
            {
                throw new InvalidDataException("Schema 4 Sparky bundles require validated entity-resolution rules and their SHA-256 source hash.");
            }

            try
            {
                bundle.EntityResolutionRules.Validate();
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException("Schema 4 Sparky bundles contain invalid entity-resolution rules.", exception);
            }
        }

        if (bundle.Languages is null || bundle.Languages.Count == 0 ||
            bundle.Items is null || bundle.ProductionRecipes is null ||
            bundle.KnowledgePassages is null || bundle.SearchIndex?.TokenToPassageIndexes is null ||
            bundle.Robots is null || bundle.RobotModules is null ||
            bundle.Npcs is null || bundle.NpcLootTables is null || bundle.NpcLootProfiles is null || bundle.AcquisitionSources is null)
        {
            throw new InvalidDataException("The Sparky bundle is missing one or more required sections.");
        }

        if (bundle.SchemaVersion == 1 &&
            (bundle.Robots.Count != 0 || bundle.RobotModules.Count != 0 || bundle.SkippedRobotCount != 0))
        {
            throw new InvalidDataException("Schema 1 Sparky bundles must not contain robot knowledge data.");
        }

        if (bundle.SkippedRobotCount < 0)
        {
            throw new InvalidDataException("The Sparky bundle contains an invalid skipped-robot count.");
        }

        if (bundle.SkippedNpcCount < 0)
        {
            throw new InvalidDataException("The Sparky bundle contains an invalid skipped-NPC count.");
        }

        if (bundle.SkippedExtensionCount < 0 || bundle.SchemaVersion < 7 && bundle.SkippedExtensionCount != 0)
        {
            throw new InvalidDataException("The Sparky bundle contains an invalid skipped-extension count.");
        }

        var languages = new Dictionary<int, SparkySupportedLanguage>();
        foreach (var language in bundle.Languages)
        {
            if (language is null ||
                !CustomDictionary.LanguageNames.TryGetValue(language.LanguageId, out var expectedName) ||
                !string.Equals(language.DisplayName, expectedName, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(language.DictionaryHash) ||
                language.Translations is null ||
                !languages.TryAdd(language.LanguageId, language))
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid or duplicate language entry.");
            }

            string actualHash = SparkyDictionaryCatalog.ComputeDictionaryHash(language.Translations);
            if (!string.Equals(actualHash, language.DictionaryHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Dictionary hash validation failed for language {language.LanguageId}.");
            }
        }

        if (!languages.ContainsKey(0))
        {
            throw new InvalidDataException("The Sparky bundle must include the canonical English dictionary (language 0).");
        }

        SparkyResponseTemplates.ValidateCoverage(languages.Keys);

        var manifestLanguages = bundle.Manifest.DictionaryHashes;
        if (manifestLanguages.Count != languages.Count || languages.Any(language =>
                !manifestLanguages.TryGetValue(language.Key, out var hash) ||
                !string.Equals(hash, language.Value.DictionaryHash, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("The Sparky bundle manifest dictionary hashes do not match its language dictionaries.");
        }

        var itemDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in bundle.Items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.DefinitionName) ||
                !itemDefinitions.Add(item.DefinitionName) || item.LocalizedViews is null ||
                languages.Keys.Any(languageId => !item.LocalizedViews.ContainsKey(languageId)) ||
                bundle.SchemaVersion >= 4 && item.TierMetadata is null)
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid item, missing schema 4 tier metadata, or incomplete localized item views.");
            }
        }

        var recipeDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var recipe in bundle.ProductionRecipes)
        {
            if (recipe is null || string.IsNullOrWhiteSpace(recipe.DefinitionName) ||
                bundle.SchemaVersion >= 4 && !recipeDefinitions.Add(recipe.DefinitionName) ||
                recipe.LocalizedViews is null ||
                languages.Keys.Any(languageId => !recipe.LocalizedViews.ContainsKey(languageId)) ||
                bundle.SchemaVersion >= 4 && recipe.TierMetadata is null)
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid or duplicate recipe, missing schema 4 tier metadata, or incomplete localized recipe views.");
            }
        }

        ValidateRobotSections(bundle, languages.Keys);
        ValidateNpcSections(bundle, languages.Keys);
        ValidateAcquisitionSections(bundle, languages.Keys);
        ValidateExtensionSections(bundle, languages.Keys);
        ValidateKnowledgeAttributions(bundle);

        for (var index = 0; index < bundle.KnowledgePassages.Count; index++)
        {
            var passage = bundle.KnowledgePassages[index];
            if (passage is null || string.IsNullOrWhiteSpace(passage.SourceId) ||
                passage.SourceCategory is not ("mechanics" or "lore") ||
                !Regex.IsMatch(passage.SourceId, @"\A[a-zA-Z0-9_-]{1,80}\z") ||
                string.IsNullOrWhiteSpace(passage.SourceRevision) ||
                string.IsNullOrWhiteSpace(passage.Sha256) || string.IsNullOrWhiteSpace(passage.Text) ||
                passage.Text.Length > SparkyKnowledgeIndexLimits.MaxPassageCharacters ||
                bundle.SchemaVersion >= 5 &&
                    (passage.Authority is not ("curated" or "opwiki") ||
                     passage.LanguageId is int passageLanguageId && !languages.ContainsKey(passageLanguageId) ||
                     passage.Authority == "opwiki" && passage.LanguageId is null) ||
                !bundle.Manifest.SourceHashes.TryGetValue(passage.SourceId, out var sourceRevision) ||
                !string.Equals(sourceRevision, passage.SourceRevision, StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(passage.Text, @"(?i)([a-z]:\\|/src/|\.cs\b|password\s*[:=]|bearer\s+[a-z0-9._-]{16,}|connection string|select\s+\*\s+from|insert\s+into|delete\s+from)"))
            {
                throw new InvalidDataException($"Sparky knowledge passage {index} has invalid, unsafe, or incomplete provenance/text.");
            }

            var actualHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passage.Text)));
            if (!string.Equals(actualHash, passage.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Sparky knowledge passage {index} failed its SHA-256 check.");
            }
        }

        foreach (var entry in bundle.SearchIndex.TokenToPassageIndexes)
        {
            if (string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null ||
                entry.Value.Any(index => index < 0 || index >= bundle.KnowledgePassages.Count))
            {
                throw new InvalidDataException("The Sparky bundle search index contains an invalid token or passage reference.");
            }
        }

        var expectedIndex = SparkyKnowledgeIndexBuilder.BuildSearchIndex(bundle.KnowledgePassages).TokenToPassageIndexes;
        if (expectedIndex.Count != bundle.SearchIndex.TokenToPassageIndexes.Count ||
            expectedIndex.Any(entry =>
                !bundle.SearchIndex.TokenToPassageIndexes.TryGetValue(entry.Key, out var actual) ||
                !entry.Value.SequenceEqual(actual)))
        {
            throw new InvalidDataException("The Sparky bundle search index does not match its passage text.");
        }

        var storedAmbiguities = bundle.SearchIndex.AmbiguousAliases;
        if (storedAmbiguities is null || storedAmbiguities.Any(ambiguity =>
                ambiguity is null || string.IsNullOrWhiteSpace(ambiguity.Alias) || ambiguity.Definitions is null ||
                ambiguity.Definitions.Count < 2 || ambiguity.Definitions.Any(string.IsNullOrWhiteSpace) ||
                ambiguity.Definitions.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ambiguity.Definitions.Count))
        {
            throw new InvalidDataException("The Sparky bundle contains an invalid alias ambiguity record.");
        }

        var expectedAmbiguities = SparkyAliasCatalog.Build(
            bundle.Languages,
            bundle.Items,
            bundle.ProductionRecipes,
            bundle.Robots,
            bundle.RobotModules,
            bundle.Npcs,
            bundle.Extensions ?? []);
        if (expectedAmbiguities.Count != storedAmbiguities.Count ||
            expectedAmbiguities.Where((expected, index) =>
                expected.LanguageId != storedAmbiguities[index].LanguageId ||
                !string.Equals(expected.Alias, storedAmbiguities[index].Alias, StringComparison.Ordinal) ||
                !expected.Definitions.SequenceEqual(storedAmbiguities[index].Definitions, StringComparer.Ordinal)).Any())
        {
            throw new InvalidDataException("The Sparky bundle alias ambiguity records do not match its localized entity names.");
        }
    }

    private static void ValidateExtensionSections(SparkyKnowledgeBundle bundle, IEnumerable<int> languageIds)
    {
        if (bundle.SchemaVersion < 7)
        {
            if (bundle.Extensions is { Count: > 0 })
                throw new InvalidDataException("Schema 1 through 6 Sparky bundles must not contain extension knowledge data.");
            return;
        }

        if (bundle.Extensions is null)
            throw new InvalidDataException("Schema 7 Sparky bundles require an extension section.");

        var languages = languageIds.ToHashSet();
        var extensionIds = new HashSet<int>();
        var definitionNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SparkyExtensionRecord? extension in bundle.Extensions)
        {
            if (extension is null || extension.ExtensionId <= 0 || !extensionIds.Add(extension.ExtensionId) ||
                string.IsNullOrWhiteSpace(extension.DefinitionName) ||
                !Regex.IsMatch(extension.DefinitionName, @"\Aext_[a-zA-Z0-9_]{1,120}\z") ||
                !definitionNames.Add(extension.DefinitionName) || extension.Rank <= 0 ||
                extension.Prerequisites is null || extension.LocalizedViews is null ||
                languages.Any(languageId => !extension.LocalizedViews.ContainsKey(languageId)) ||
                extension.LocalizedViews.Keys.Any(languageId => !languages.Contains(languageId)))
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid extension record or incomplete localized views.");
            }

            var prerequisites = new HashSet<int>();
            foreach (SparkyExtensionPrerequisite? prerequisite in extension.Prerequisites)
            {
                if (prerequisite is null || prerequisite.ExtensionId <= 0 || prerequisite.ExtensionId == extension.ExtensionId ||
                    prerequisite.RequiredLevel <= 0 || !prerequisites.Add(prerequisite.ExtensionId))
                {
                    throw new InvalidDataException($"Extension '{extension.DefinitionName}' contains an invalid or duplicate prerequisite.");
                }
            }

            foreach (SparkyLocalizedExtensionView? view in extension.LocalizedViews.Values)
            {
                if (view is null || !IsSafeOptionalPublicText(view.DisplayName, [extension.DefinitionName]) ||
                    !IsSafeOptionalPublicText(view.Description, [extension.DefinitionName]) ||
                    view.Description is { Length: > 2000 })
                {
                    throw new InvalidDataException($"Extension '{extension.DefinitionName}' contains unsafe localized public text.");
                }

                if (view.Effect is not { } effect)
                    continue;

                bool knownFormula = effect.Formula is "Add" or "Modifier" or "Inverse";
                bool multiplierRequired = effect.Formula is "Modifier" or "Inverse";
                if (effect.AggregateFieldId <= 0 || !knownFormula ||
                    !double.IsFinite(effect.PerLevelContribution) ||
                    effect.Digits is < 0 or > 15 ||
                    multiplierRequired != effect.NormalizedMultiplier.HasValue ||
                    effect.NormalizedMultiplier is double normalizedMultiplier &&
                        (!double.IsFinite(normalizedMultiplier) || normalizedMultiplier <= 0) ||
                    !IsSafePublicText(effect.FieldLabel, [extension.DefinitionName]) ||
                    !IsSafeOptionalPublicText(effect.Unit, [extension.DefinitionName]))
                {
                    throw new InvalidDataException($"Extension '{extension.DefinitionName}' contains invalid aggregate effect metadata.");
                }
            }

            if (!extension.LocalizedViews.TryGetValue(0, out SparkyLocalizedExtensionView? englishView) || englishView is null ||
                string.IsNullOrWhiteSpace(englishView.DisplayName))
            {
                throw new InvalidDataException($"Extension '{extension.DefinitionName}' is missing its canonical English display name.");
            }
        }

        var validExtensionIds = extensionIds;
        foreach (SparkyExtensionRecord extension in bundle.Extensions)
        {
            if (extension.Prerequisites.Any(prerequisite => !validExtensionIds.Contains(prerequisite.ExtensionId)))
                throw new InvalidDataException($"Extension '{extension.DefinitionName}' references a missing prerequisite.");
        }
    }

    private static void ValidateNpcSections(SparkyKnowledgeBundle bundle, IEnumerable<int> languageIds)
    {
        if (bundle.SchemaVersion < 6)
        {
            if (bundle.Npcs.Count != 0 || bundle.NpcLootTables.Count != 0 || bundle.NpcLootProfiles.Count != 0 || bundle.AcquisitionSources.Count != 0)
                throw new InvalidDataException("Schema 1 through 5 Sparky bundles must not contain NPC or acquisition-source data.");
            return;
        }

        var languages = languageIds.ToHashSet();
        var definitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SparkyNpcRecord? npc in bundle.Npcs)
        {
            if (npc is null || string.IsNullOrWhiteSpace(npc.DefinitionName) ||
                !definitions.Add(npc.DefinitionName) || npc.LocalizedViews is null ||
                languages.Any(languageId => !npc.LocalizedViews.ContainsKey(languageId)) ||
                npc.LocalizedViews.Keys.Any(languageId => !languages.Contains(languageId)))
                throw new InvalidDataException("The Sparky bundle contains an invalid NPC record or incomplete localized views.");

            foreach (SparkyLocalizedNpcView? view in npc.LocalizedViews.Values)
            {
                if (view is null || !IsSafeOptionalPublicText(view.DisplayName, [npc.DefinitionName]) || view.Stats is null)
                    throw new InvalidDataException($"NPC '{npc.DefinitionName}' contains an invalid localized view.");
                ValidateStats(view.Stats, $"NPC '{npc.DefinitionName}' stats", [npc.DefinitionName]);
            }
        }

        var lootTables = new Dictionary<string, SparkyNpcLootTable>(StringComparer.Ordinal);
        foreach (SparkyNpcLootTable? table in bundle.NpcLootTables)
        {
            if (table is null || string.IsNullOrWhiteSpace(table.TableId) ||
                !Regex.IsMatch(table.TableId, @"\A[a-zA-Z0-9_-]{1,100}\z") ||
                !lootTables.TryAdd(table.TableId, table) || table.Source is not ("npc" or "flock") || table.Entries is null)
                throw new InvalidDataException("The Sparky bundle contains an invalid or duplicate NPC loot table.");

            foreach (SparkyNpcLootEntry? entry in table.Entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.ItemDefinitionName) ||
                    !bundle.Languages.Any(language => language.Translations.ContainsKey(entry.ItemDefinitionName)) ||
                    entry.MinimumQuantity < 0 || entry.MaximumQuantity < entry.MinimumQuantity ||
                    !double.IsFinite(entry.Probability) || entry.Probability is < 0 or > 1)
                    throw new InvalidDataException($"NPC loot table '{table.TableId}' contains an invalid loot entry.");
            }
        }

        var profileIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SparkyNpcLootProfile? profile in bundle.NpcLootProfiles)
        {
            if (profile is null || string.IsNullOrWhiteSpace(profile.ProfileId) || !profileIds.Add(profile.ProfileId) ||
                !definitions.Contains(profile.NpcDefinitionName) || profile.SpawnRegions is null)
                throw new InvalidDataException("The Sparky bundle contains an invalid NPC loot profile.");

            if (profile.NpcLootTableId is not null &&
                (!lootTables.TryGetValue(profile.NpcLootTableId, out SparkyNpcLootTable? npcTable) || npcTable.Source != "npc"))
                throw new InvalidDataException($"NPC loot profile '{profile.ProfileId}' references a missing or incompatible NPC loot table.");
            if (profile.FlockLootTableId is not null &&
                (!lootTables.TryGetValue(profile.FlockLootTableId, out SparkyNpcLootTable? flockTable) || flockTable.Source != "flock"))
                throw new InvalidDataException($"NPC loot profile '{profile.ProfileId}' references a missing or incompatible flock loot table.");
        }

        foreach (SparkyNpcSpawnRegion? region in bundle.NpcLootProfiles.SelectMany(profile => profile.SpawnRegions))
        {
            if (region is null || region.LocalizedViews is null ||
                languages.Any(languageId => !region.LocalizedViews.ContainsKey(languageId)) ||
                region.LocalizedViews.Keys.Any(languageId => !languages.Contains(languageId)) ||
                region.LocalizedViews.Values.Any(view => view is null ||
                    !IsSafeOptionalPublicText(view.ZoneName, []) || !IsSafeOptionalPublicText(view.PresenceName, [])))
                throw new InvalidDataException("The Sparky bundle contains an invalid NPC spawn-region label.");
        }
    }

    private static void ValidateAcquisitionSections(SparkyKnowledgeBundle bundle, IEnumerable<int> languageIds)
    {
        if (bundle.SchemaVersion < 6)
            return;

        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SparkyAcquisitionSource? source in bundle.AcquisitionSources)
        {
            if (source is null || string.IsNullOrWhiteSpace(source.SourceId) ||
                !Regex.IsMatch(source.SourceId, @"\A[a-zA-Z0-9_-]{1,100}\z") || !sourceIds.Add(source.SourceId) ||
                source.SourceKind is not ("mission" or "artifact" or "relic" or "intrusion" or "training" or "item_shop") ||
                string.IsNullOrWhiteSpace(source.SourceNameKey) && string.IsNullOrWhiteSpace(source.SourceFallbackKey) ||
                source.Entries is null || (source.RequirementLabelKey is null) != (source.RequirementValue is null))
                throw new InvalidDataException("The Sparky bundle contains an invalid acquisition source.");

            foreach (SparkyAcquisitionEntry? entry in source.Entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.ItemDefinitionName) ||
                    !bundle.Languages.Any(language => language.Translations.ContainsKey(entry.ItemDefinitionName)) ||
                    entry.MinimumQuantity < 0 || entry.MaximumQuantity < entry.MinimumQuantity ||
                    entry.Probability is double probability && (!double.IsFinite(probability) || probability is < 0 or > 1) ||
                    entry.RequirementParts?.Any(part => part is null || string.IsNullOrWhiteSpace(part.TranslationKey) || string.IsNullOrWhiteSpace(part.Value)) == true)
                    throw new InvalidDataException($"Acquisition source '{source.SourceId}' contains an invalid item entry.");
            }
        }
    }

    private static void ValidateKnowledgeAttributions(SparkyKnowledgeBundle bundle)
    {
        if (bundle.SchemaVersion < 5)
        {
            return;
        }

        IReadOnlyList<SparkyKnowledgeAttribution> attributions = bundle.Manifest.KnowledgeAttributions ?? [];
        IReadOnlyList<SparkyKnowledgeLicenseNotice> licenseNotices = bundle.Manifest.KnowledgeLicenseNotices ?? [];
        var noticesById = new Dictionary<string, SparkyKnowledgeLicenseNotice>(StringComparer.Ordinal);
        foreach (SparkyKnowledgeLicenseNotice? notice in licenseNotices)
        {
            if (notice is null || !IsValidLicenseId(notice.LicenseId) ||
                string.IsNullOrWhiteSpace(notice.Text) || notice.Text.Length > 100_000 ||
                !IsSafeMetadataText(notice.Text) || !noticesById.TryAdd(notice.LicenseId, notice))
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid or duplicate knowledge license notice.");
            }
        }

        var attributionSourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SparkyKnowledgeAttribution? attribution in attributions)
        {
            if (attribution is null ||
                attribution.SourceId is null ||
                !Regex.IsMatch(attribution.SourceId, @"\A[a-zA-Z0-9_-]{1,80}\z") ||
                !bundle.Manifest.SourceHashes.ContainsKey(attribution.SourceId) ||
                !attributionSourceIds.Add(attribution.SourceId) ||
                string.IsNullOrWhiteSpace(attribution.RepositoryId) || attribution.RepositoryId.Length > 200 ||
                attribution.RepositoryId.Any(char.IsControl) || attribution.RepositoryId.Contains('\\') ||
                !IsNormalizedRelativePath(attribution.RelativePath) || !IsValidLicenseId(attribution.LicenseId) ||
                string.IsNullOrWhiteSpace(attribution.AttributionText) || attribution.AttributionText.Length > 500 ||
                !IsSafeMetadataText(attribution.AttributionText) ||
                attribution.RepositoryRevision is { Length: > 128 } ||
                attribution.RepositoryRevision is not null && !IsSafeMetadataText(attribution.RepositoryRevision) ||
                !noticesById.ContainsKey(attribution.LicenseId))
            {
                throw new InvalidDataException("The Sparky bundle contains invalid or unmatched knowledge attribution metadata.");
            }
        }

        if (bundle.KnowledgePassages.Any(passage => passage is not null && passage.Authority == "opwiki" &&
                !attributionSourceIds.Contains(passage.SourceId)))
        {
            throw new InvalidDataException("Every OPWiki passage must have matching source attribution and a license notice.");
        }

        if (noticesById.Keys.Any(licenseId => !attributions.Any(attribution =>
                attribution is not null && string.Equals(attribution.LicenseId, licenseId, StringComparison.Ordinal))))
        {
            throw new InvalidDataException("The Sparky bundle contains an unmatched knowledge license notice.");
        }
    }

    private static bool IsValidLicenseId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 80 && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '+' or '-');

    private static bool IsNormalizedRelativePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Contains('\\') ||
            Path.IsPathRooted(value) || value.Contains(':'))
        {
            return false;
        }

        return value.Split('/').All(component => component.Length > 0 && component is not ("." or "..") &&
            !component.EndsWith(' ') && !component.EndsWith('.'));
    }

    private static bool IsSafeMetadataText(string value) =>
        !value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));

    private static void ValidateRobotSections(SparkyKnowledgeBundle bundle, IEnumerable<int> languageIds)
    {
        var languageSet = languageIds.ToHashSet();
        var moduleDefinitions = new HashSet<string>(
            bundle.RobotModules.Where(module => module is not null && !string.IsNullOrWhiteSpace(module.DefinitionName))
                .Select(module => module.DefinitionName),
            StringComparer.OrdinalIgnoreCase);
        var robotDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SparkyRobotRecord? robot in bundle.Robots)
        {
            if (robot is null || string.IsNullOrWhiteSpace(robot.DefinitionName) ||
                !robotDefinitions.Add(robot.DefinitionName) || robot.ComponentDefinitionNames is null ||
                robot.ComponentDefinitionNames.Any(string.IsNullOrWhiteSpace) ||
                robot.ComponentDefinitionNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != robot.ComponentDefinitionNames.Count ||
                robot.Compatibility is null || robot.ChassisBonusSources is null || robot.LocalizedViews is null ||
                bundle.SchemaVersion >= 4 && robot.TierMetadata is null ||
                languageSet.Any(languageId => !robot.LocalizedViews.ContainsKey(languageId)) ||
                robot.LocalizedViews.Keys.Any(languageId => !languageSet.Contains(languageId)))
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid robot record or incomplete localized robot views.");
            }

            var componentDefinitions = new HashSet<string>(robot.ComponentDefinitionNames, StringComparer.OrdinalIgnoreCase);
            foreach (SparkyRobotChassisBonusSource? source in robot.ChassisBonusSources)
            {
                if (source is null || source.ExtensionId <= 0 || source.AggregateFieldId <= 0 ||
                    !double.IsFinite(source.BonusPerLevel) || source.Metadata is null ||
                    !double.IsFinite(source.Metadata.MeasurementMultiplier) ||
                    !double.IsFinite(source.Metadata.MeasurementOffset) || source.ComponentDefinitionNames is null ||
                    source.ComponentDefinitionNames.Count == 0 ||
                    source.ComponentDefinitionNames.Any(name => !componentDefinitions.Contains(name)))
                {
                    throw new InvalidDataException($"Robot '{robot.DefinitionName}' contains an invalid chassis-bonus source.");
                }
            }

            var componentSlotCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, SparkyLocalizedRobotView> localizedEntry in robot.LocalizedViews)
            {
                SparkyLocalizedRobotView? view = localizedEntry.Value;
                if (view is null || view.AssembledStats is null || view.Components is null || view.ChassisBonuses is null ||
                    !IsSafeOptionalPublicText(view.DisplayName, [robot.DefinitionName]))
                {
                    throw new InvalidDataException($"Robot '{robot.DefinitionName}' contains an invalid localized view.");
                }

                ValidateStats(view.AssembledStats, $"robot '{robot.DefinitionName}' assembled stats", [robot.DefinitionName]);
                var localizedComponentDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (SparkyLocalizedRobotComponentView? component in view.Components)
                {
                    if (component is null || string.IsNullOrWhiteSpace(component.DefinitionName) ||
                        !componentDefinitions.Contains(component.DefinitionName) || component.SlotCount < 0 ||
                        bundle.SchemaVersion >= 6 && component.ComponentType is not ("Head" or "Chassis" or "Leg") ||
                        string.IsNullOrWhiteSpace(component.DisplayName) ||
                        !localizedComponentDefinitions.Add(component.DefinitionName) ||
                        !IsSafePublicText(component.DisplayName, [robot.DefinitionName, component.DefinitionName]) ||
                        component.Stats is null)
                    {
                        throw new InvalidDataException($"Robot '{robot.DefinitionName}' contains an invalid localized component.");
                    }

                    componentSlotCounts[component.DefinitionName] = component.SlotCount;
                    ValidateStats(component.Stats, $"robot '{robot.DefinitionName}' component stats", [robot.DefinitionName, component.DefinitionName]);
                }

                foreach (SparkyLocalizedChassisBonus? bonus in view.ChassisBonuses)
                {
                    var forbiddenNames = new List<string> { robot.DefinitionName };
                    forbiddenNames.AddRange(robot.ComponentDefinitionNames);
                    if (bonus is null || bonus.ExtensionLevel != 1 ||
                        !IsFiniteNumber(bonus.Value) || string.IsNullOrWhiteSpace(bonus.ExtensionName) ||
                        !IsSafePublicText(bonus.ExtensionName, forbiddenNames) ||
                        string.IsNullOrWhiteSpace(bonus.PropertyName) ||
                        !IsSafePublicText(bonus.PropertyName, forbiddenNames) || bonus.ComponentNames is null ||
                        bonus.ComponentNames.Count == 0 ||
                        bonus.ComponentNames.Any(name => string.IsNullOrWhiteSpace(name) || !IsSafePublicText(name, forbiddenNames)) ||
                        !IsSafeOptionalPublicText(bonus.Unit, forbiddenNames))
                    {
                        throw new InvalidDataException($"Robot '{robot.DefinitionName}' contains an invalid localized chassis bonus.");
                    }
                }
            }

            var compatibilityKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SparkyRobotCompatibility? relation in robot.Compatibility)
            {
                if (relation is null || string.IsNullOrWhiteSpace(relation.ComponentDefinitionName) ||
                    string.IsNullOrWhiteSpace(relation.ModuleDefinitionName) ||
                    !componentDefinitions.Contains(relation.ComponentDefinitionName) ||
                    !moduleDefinitions.Contains(relation.ModuleDefinitionName) || relation.EligibleSlots is null ||
                    relation.EligibleSlots.Count == 0 || relation.EligibleSlots.Any(slot => slot < 1) ||
                    relation.EligibleSlots.Distinct().Count() != relation.EligibleSlots.Count ||
                    componentSlotCounts.TryGetValue(relation.ComponentDefinitionName, out int slotCount) &&
                    relation.EligibleSlots.Any(slot => slot > slotCount) ||
                    !compatibilityKeys.Add($"{relation.ComponentDefinitionName}\0{relation.ModuleDefinitionName}"))
                {
                    throw new InvalidDataException($"Robot '{robot.DefinitionName}' contains an invalid or dangling compatibility reference.");
                }
            }
        }

        var seenModuleDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SparkyRobotModuleRecord? module in bundle.RobotModules)
        {
            if (module is null || string.IsNullOrWhiteSpace(module.DefinitionName) ||
                !seenModuleDefinitions.Add(module.DefinitionName) ||
                (bundle.SchemaVersion >= 3 && module.IsLaser is null) ||
                (bundle.SchemaVersion >= 4 && module.TierMetadata is null) ||
                module.LocalizedViews is null ||
                languageSet.Any(languageId => !module.LocalizedViews.ContainsKey(languageId)) ||
                module.LocalizedViews.Keys.Any(languageId => !languageSet.Contains(languageId)))
            {
                throw new InvalidDataException("The Sparky bundle contains an invalid robot module or incomplete localized module views.");
            }

            foreach (SparkyLocalizedRobotModuleView? view in module.LocalizedViews.Values)
            {
                if (view is null || view.CpuAndPowerGridStats is null ||
                    !IsSafeOptionalPublicText(view.DisplayName, [module.DefinitionName]))
                {
                    throw new InvalidDataException($"Robot module '{module.DefinitionName}' contains an invalid localized view.");
                }

                ValidateStats(view.CpuAndPowerGridStats, $"robot module '{module.DefinitionName}' stats", [module.DefinitionName]);
            }
        }
    }

    private static void ValidateStats(IEnumerable<AnswerStat> stats, string description, IReadOnlyList<string> internalNames)
    {
        foreach (AnswerStat? stat in stats)
        {
            if (stat is null || string.IsNullOrWhiteSpace(stat.Label) || !IsSafePublicText(stat.Label, internalNames) || !IsFiniteNumber(stat.Value) ||
                !IsSafeOptionalPublicText(stat.Unit, internalNames))
            {
                throw new InvalidDataException($"The Sparky bundle contains invalid or non-finite {description}.");
            }
        }
    }

    private static bool IsFiniteNumber(string value)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number);
    }

    private static bool IsSafeOptionalPublicText(string? value, IReadOnlyList<string> internalNames)
    {
        return value is null || (!string.IsNullOrWhiteSpace(value) && IsSafePublicText(value, internalNames));
    }

    private static bool IsSafePublicText(string? value, IReadOnlyList<string> internalNames)
    {
        return !string.IsNullOrWhiteSpace(value) &&
               (!internalNames.Any(name => string.Equals(value, name, StringComparison.OrdinalIgnoreCase)) &&
                !Regex.IsMatch(value, @"\A(?:def_[a-z0-9_]+|ext_[a-z0-9_]+|Aggregate_(?:unknown_)?[0-9]+|[0-9]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }
}

internal static class SparkyAliasCatalog
{
    private static readonly Regex WordPattern = new("[\\p{L}\\p{N}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<SparkyAliasAmbiguity> Build(
        IReadOnlyList<SparkySupportedLanguage> languages,
        IReadOnlyList<WeaponItem> items,
        IReadOnlyList<ProductionRecipe> recipes,
        IReadOnlyList<SparkyRobotRecord>? robots = null,
        IReadOnlyList<SparkyRobotModuleRecord>? robotModules = null,
        IReadOnlyList<SparkyNpcRecord>? npcs = null,
        IReadOnlyList<SparkyExtensionRecord>? extensions = null)
    {
        var ambiguities = new List<SparkyAliasAmbiguity>();
        foreach (var language in languages.OrderBy(language => language.LanguageId))
        {
            var aliases = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                item.LocalizedViews.TryGetValue(language.LanguageId, out var view);
                string? localizedName = view?.HasLocalizedDisplayName == true ? view.DisplayName : null;
                Add(localizedName, item.DefinitionName);
                Add(item.DisplayName, item.DefinitionName);
            }

            foreach (var recipe in recipes)
            {
                recipe.LocalizedViews.TryGetValue(language.LanguageId, out var view);
                Add(view?.DisplayName, recipe.DefinitionName);
                Add(recipe.DisplayName, recipe.DefinitionName);
            }

            foreach (SparkyRobotRecord robot in robots ?? [])
            {
                robot.LocalizedViews.TryGetValue(language.LanguageId, out SparkyLocalizedRobotView? view);
                Add(view?.DisplayName, robot.DefinitionName);
            }

            foreach (SparkyRobotModuleRecord module in robotModules ?? [])
            {
                module.LocalizedViews.TryGetValue(language.LanguageId, out SparkyLocalizedRobotModuleView? view);
                Add(view?.DisplayName, module.DefinitionName);
            }

            foreach (SparkyNpcRecord npc in npcs ?? [])
            {
                npc.LocalizedViews.TryGetValue(language.LanguageId, out SparkyLocalizedNpcView? view);
                Add(view?.DisplayName, npc.DefinitionName);
            }

            foreach (SparkyExtensionRecord extension in extensions ?? [])
            {
                extension.LocalizedViews.TryGetValue(language.LanguageId, out SparkyLocalizedExtensionView? view);
                Add(view?.DisplayName, extension.DefinitionName);
            }

            ambiguities.AddRange(aliases
                .Where(entry => entry.Value.Count > 1)
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new SparkyAliasAmbiguity(
                    language.LanguageId,
                    entry.Key,
                    entry.Value.OrderBy(name => name, StringComparer.Ordinal).ToArray())));

            void Add(string? name, string definitionName)
            {
                if (string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), definitionName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                string alias = Normalize(name);
                if (alias.Length == 0)
                {
                    return;
                }

                if (!aliases.TryGetValue(alias, out var definitions))
                {
                    definitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    aliases.Add(alias, definitions);
                }

                definitions.Add(definitionName);
            }
        }

        return ambiguities;
    }

    private static string Normalize(string value) => string.Join(' ', WordPattern.Matches(value)
        .Select(match => match.Value.ToLowerInvariant()));
}
