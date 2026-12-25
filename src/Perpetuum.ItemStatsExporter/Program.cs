using System.Text.Json;
using System.Runtime.Versioning;
using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Perpetuum.Bootstrapper;
using Perpetuum.Data;
using Perpetuum.EntityFramework;
using Perpetuum.ExportedTypes;
using Perpetuum.Items;
using Perpetuum.Items.Ammos;
using Perpetuum.Items.Templates;
using Perpetuum.Modules.Weapons;
using Perpetuum.Services.ProductionEngine;
using Perpetuum.Services.ExtensionService;
using Perpetuum.Services.Looting;
using Perpetuum.Zones.NpcSystem.Presences;
using Perpetuum.Zones.NpcSystem.Presences.InterzonePresences;

[assembly: SupportedOSPlatform("windows")]

namespace Perpetuum.ItemStatsExporter;

internal static class Program
{
    private static readonly CategoryFlags[] WeaponCategories =
    [
        CategoryFlags.cf_small_lasers,
        CategoryFlags.cf_medium_lasers,
        CategoryFlags.cf_large_lasers,
        CategoryFlags.cf_small_railguns,
        CategoryFlags.cf_medium_railguns,
        CategoryFlags.cf_large_railguns,
        CategoryFlags.cf_small_single_projectile,
        CategoryFlags.cf_medium_single_projectile,
        CategoryFlags.cf_hell_cannons,
        CategoryFlags.cf_raven_cannons,
        CategoryFlags.cf_sentry_turret_guns,
        CategoryFlags.cf_small_missile_launchers,
        CategoryFlags.cf_medium_missile_launchers,
        CategoryFlags.cf_large_missile_launchers
    ];

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] is "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        bool validArguments =
            (args.Length == 3 && args[0] is not "--serve" and not "--build-knowledge" and not "--validate-bundle") ||
            (args.Length == 4 && args[0] == "--ask") ||
            (args.Length == 2 && args[0] is "--serve" or "--validate-bundle") ||
            (args.Length == 4 && args[0] == "--serve" && args[2] == "--config") ||
            (args.Length == 7 && args[0] == "--build-knowledge");

        if (!validArguments)
        {
            PrintUsage();
            return 2;
        }

        try
        {
            if (args[0] == "--validate-bundle")
            {
                var bundle = ReadKnowledgeBundle(args[1]);
                Console.WriteLine($"Valid Sparky knowledge bundle {bundle.Manifest.BundleVersion} ({bundle.Languages.Count} languages, {bundle.Items.Count} items, {bundle.ProductionRecipes.Count} recipes, {bundle.KnowledgePassages.Count} knowledge passages, {bundle.Robots.Count} robots, {bundle.RobotModules.Count} robot modules, {bundle.SkippedRobotCount} skipped robots, {bundle.Npcs.Count} NPCs, {bundle.NpcLootTables.Count} NPC loot tables, {bundle.NpcLootProfiles.Count} NPC loot profiles, {bundle.AcquisitionSources.Count} acquisition sources, {bundle.SkippedNpcCount} skipped NPCs, {bundle.Extensions?.Count ?? 0} extensions).");
                return 0;
            }

            if (args[0] == "--build-knowledge")
            {
                var bundle = BuildKnowledgeBundle(args[1], args[2], args[3], args[4], args[5]);
                WriteJson(bundle, args[6]);
                Console.WriteLine($"Built Sparky knowledge bundle {bundle.Manifest.BundleVersion} with {bundle.Languages.Count} languages, {bundle.Items.Count} items, {bundle.ProductionRecipes.Count} recipes, {bundle.Robots.Count} robots, {bundle.RobotModules.Count} robot modules, {bundle.SkippedRobotCount} skipped robots, {bundle.Npcs.Count} NPCs, {bundle.NpcLootTables.Count} NPC loot tables, {bundle.NpcLootProfiles.Count} NPC loot profiles, {bundle.AcquisitionSources.Count} acquisition sources, {bundle.SkippedNpcCount} skipped NPCs, {bundle.Extensions?.Count ?? 0} extensions, and {bundle.SkippedExtensionCount} skipped extensions.");
                Console.WriteLine($"OPWiki passages: {bundle.KnowledgePassages.Count(passage => passage.Authority == "opwiki")}; languages: {string.Join(", ", bundle.KnowledgePassages.Where(passage => passage.Authority == "opwiki").Select(passage => passage.LanguageId).Distinct().Order())}");
                Console.WriteLine($"OPWiki articles: {bundle.Manifest.KnowledgeAttributions?.Count ?? 0}; licenses: {string.Join(", ", bundle.Manifest.KnowledgeLicenseNotices?.Select(notice => notice.LicenseId) ?? [])}");
                Console.WriteLine($"Bundle: {Path.GetFullPath(args[6])}");
                return 0;
            }

            if (args[0] == "--serve")
            {
                var configurationPath = args.Length == 4 ? args[3] : null;
                using var options = SparkyServiceOptions.Load(args[1], configurationPath);
                var bundle = ReadKnowledgeBundleOrLegacy(options.ExportPath);
                return await SparkyHttpService.RunAsync(bundle, options, CancellationToken.None);
            }

            if (args[0] == "--ask")
            {
                var askExport = ReadExportOrBundle(args[1]);
                var lookup = ItemStatsLookup.Resolve(args[3], askExport.Items, askExport.ProductionRecipes);
                if (lookup.Status != "found" || lookup.Item is null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(lookup, JsonOutputOptions));
                    return 0;
                }

                var baseUrl = Environment.GetEnvironmentVariable("SPARKY_LMSTUDIO_BASE_URL") ?? "http://localhost:1234/v1";
                var maxAnswerCharacters = ReadMaxAnswerCharacters();
                var maxCompletionTokens = ReadPositiveIntegerSetting("SPARKY_LMSTUDIO_MAX_COMPLETION_TOKENS", 700);
                var timeoutSeconds = ReadPositiveIntegerSetting("SPARKY_LMSTUDIO_TIMEOUT_SECONDS", 120);
                var answer = await LocalModelAnswerer.AnswerAsync(
                    baseUrl,
                    args[2],
                    args[3],
                    lookup.Item,
                    maxAnswerCharacters,
                    maxCompletionTokens,
                    TimeSpan.FromSeconds(timeoutSeconds),
                    apiToken: Environment.GetEnvironmentVariable("SPARKY_LMSTUDIO_API_TOKEN"));

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    Status = "answered",
                    Query = args[3],
                    Item = lookup.Item.DisplayName,
                    Answer = answer
                }, JsonOutputOptions));
                return 0;
            }

            if (args[0] == "--answer")
            {
                var answerExport = ReadExportOrBundle(args[1]);
                var response = ItemStatsLookup.Resolve(args[2], answerExport.Items, answerExport.ProductionRecipes);
                Console.WriteLine(JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }

            if (args[0] == "--project-existing")
            {
                var existingExport = JsonSerializer.Deserialize<ExportDocument>(File.ReadAllText(args[1]))
                    ?? throw new InvalidDataException("The input export did not contain a JSON object.");

                foreach (var item in existingExport.Items)
                {
                    item.AnswerView = BuildAnswerView(item);
                }

                WriteExport(existingExport, args[2]);
                Console.WriteLine($"Added answer views for {existingExport.Items.Count} weapon modules.");
                return 0;
            }

            var translations = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(args[1]),
                new JsonSerializerOptions { AllowTrailingCommas = true })
                ?? throw new InvalidDataException("The translation dictionary did not contain a JSON object.");

            using var runtime = OfflineContentRuntime.Initialize(args[0]);
            var reader = runtime.Resolve<IEntityDefaultReader>();
            var metadata = LoadAggregateMetadata(translations);
            var data = BuildExport(reader, translations, metadata);

            WriteExport(data, args[2]);
            var outputPath = Path.GetFullPath(args[2]);
            Console.WriteLine($"Exported {data.Items.Count} translated weapon modules and {data.ProductionRecipes.Count} production recipes to {outputPath}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static readonly JsonSerializerOptions JsonOutputOptions = new() { WriteIndented = true };

    private static void ValidateExportDocument(ExportDocument export)
    {
        if (export.Items is null || export.ProductionRecipes is null)
        {
            throw new InvalidDataException("The input export has an invalid structure.");
        }

        var definitionNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in export.Items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.DefinitionName) ||
                string.IsNullOrWhiteSpace(item.DisplayName) || !definitionNames.Add(item.DefinitionName) ||
                item.AnswerView is null || item.AnswerView.Stats is null ||
                item.AnswerView.Stats.Any(stat => stat is null || string.IsNullOrWhiteSpace(stat.Label)) ||
                item.AnswerView.AmmoVariants is null ||
                item.AnswerView.AmmoVariants.Any(ammo => ammo is null ||
                    string.IsNullOrWhiteSpace(ammo.DisplayName) || ammo.Damage is null ||
                    ammo.Damage.Any(damage => damage is null)))
            {
                throw new InvalidDataException("The input export has an invalid structure.");
            }
        }

        foreach (var recipe in export.ProductionRecipes)
        {
            if (recipe is null || string.IsNullOrWhiteSpace(recipe.DefinitionName) ||
                (recipe.AnswerView is not null && string.IsNullOrWhiteSpace(recipe.DisplayName)) ||
                (recipe.DisplayName is not null && string.IsNullOrWhiteSpace(recipe.DisplayName)) ||
                (recipe.AnswerView is not null && (recipe.AnswerView.Components is null ||
                    recipe.AnswerView.Components.Any(component => component is null ||
                        string.IsNullOrWhiteSpace(component.DisplayName)))) ||
                (recipe.FullMaterialsAnswerView is not null &&
                    (recipe.FullMaterialsAnswerView.Materials is null ||
                     recipe.FullMaterialsAnswerView.Materials.Any(material => material is null ||
                         string.IsNullOrWhiteSpace(material.DisplayName)))))
            {
                throw new InvalidDataException("The input export has an invalid structure.");
            }
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: Perpetuum.ItemStatsExporter <GameRoot> <customDictionary/0.json> <output.json>");
        Console.WriteLine("   or: Perpetuum.ItemStatsExporter --project-existing <input.json> <output.json>");
        Console.WriteLine("   or: Perpetuum.ItemStatsExporter --answer <input.json> <question>");
        Console.WriteLine("   or: Perpetuum.ItemStatsExporter --ask <input.json> <model-id> <question>");
        Console.WriteLine("   or: Perpetuum.ItemStatsExporter --serve <input.json> [--config <settings.json>]");
        Console.WriteLine("   or: Perpetuum.ItemStatsExporter --build-knowledge <game-root> <custom-dictionary-dir> <source-root> <lore-root> <opwiki-root> <bundle-path>");
        Console.WriteLine("   or: Perpetuum.ItemStatsExporter --validate-bundle <bundle-path>");
        Console.WriteLine("Runs offline and does not start the game server.");
        Console.WriteLine("--ask sends only the matched item's verified stats, ammo, recipe, and full-material facts to LM Studio.");
        Console.WriteLine("SPARKY_LMSTUDIO_BASE_URL defaults to http://localhost:1234/v1.");
        Console.WriteLine("SPARKY_LMSTUDIO_MAX_COMPLETION_TOKENS defaults to 700.");
        Console.WriteLine("SPARKY_MAX_ANSWER_CHARACTERS defaults to 2000.");
        Console.WriteLine("--serve requires a 32+ character SPARKY_API_TOKEN and SPARKY_LMSTUDIO_MODEL_ID, supplied by environment or --config.");
        Console.WriteLine("The --config file uses DPAPI-protected secret values; create it with tools/Configure-SparkyServiceSettings.ps1 and protect its NTFS ACL.");
        Console.WriteLine("--serve uses SPARKY_SERVICE_URL (HTTPS loopback only; default https://127.0.0.1:5080). SPARKY_SERVICE_CERT_PATH is required.");
        Console.WriteLine("SPARKY_SERVICE_CERT_PASSWORD optionally supplies the PFX password.");
        Console.WriteLine("Set SPARKY_TUNNEL_ENABLED=true to supervise the configured reverse SSH tunnel.");
        Console.WriteLine("Tunnel settings: SPARKY_SSH_HOST, SPARKY_SSH_PORT, SPARKY_SSH_USER, SPARKY_SSH_PRIVATE_KEY_PATH, SPARKY_SSH_KNOWN_HOSTS_PATH, SPARKY_VDM_FORWARD_PORT.");
        Console.WriteLine("Optional tunnel settings: SPARKY_SSH_CLIENT_PATH, SPARKY_SSH_RECONNECT_MIN_SECONDS, SPARKY_SSH_RECONNECT_MAX_SECONDS.");
        Console.WriteLine("Service limits: SPARKY_MAX_REQUEST_BODY_BYTES, SPARKY_MAX_QUESTION_CHARACTERS, SPARKY_SERVICE_MAX_CONCURRENCY.");
        Console.WriteLine("Inference limits: SPARKY_LMSTUDIO_TIMEOUT_SECONDS and SPARKY_LMSTUDIO_MAX_COMPLETION_TOKENS.");
    }

    private static int ReadMaxAnswerCharacters()
    {
        return ReadPositiveIntegerSetting("SPARKY_MAX_ANSWER_CHARACTERS", 2000);
    }

    private static int ReadPositiveIntegerSetting(string settingName, int defaultValue)
    {
        var configuredValue = Environment.GetEnvironmentVariable(settingName);
        if (string.IsNullOrWhiteSpace(configuredValue))
        {
            return defaultValue;
        }

        if (!int.TryParse(configuredValue, out var value) || value < 1)
        {
            throw new InvalidDataException($"{settingName} must be a positive integer.");
        }

        return value;
    }

    private static ExportDocument BuildExport(
        IEntityDefaultReader reader,
        IReadOnlyDictionary<string, string> translations,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata,
        SparkyDictionaryCatalog? dictionaryCatalog = null,
        IReadOnlyDictionary<int, SparkyEntityTierMetadata>? tierMetadata = null)
    {
        var items = new List<WeaponItem>();
        var definitions = reader.GetAll().ToArray();
        var productionRecipes = BuildProductionRecipes(definitions, translations, tierMetadata);
        var translatedDefinitions = definitions
            .Where(definition => definition.CategoryFlags.IsAny(WeaponCategories))
            .Where(definition => translations.ContainsKey(definition.Name))
            .ToDictionary(definition => definition.Definition);

        foreach (var definition in translatedDefinitions.Values.OrderBy(definition => translations[definition.Name], StringComparer.OrdinalIgnoreCase))
        {
            if (Entity.Factory.CreateWithRandomEID(definition) is not WeaponModule module)
            {
                continue;
            }

            // GetEntityDefaults initializes the item after the factory has initialized it.
            // Mirror that path so the exported baseline matches the client's default payload.
            module.Initialize();
            var item = new WeaponItem
            {
                DefinitionName = definition.Name,
                DisplayName = translations[definition.Name],
                TierMetadata = GetTierMetadata(tierMetadata, definition.Definition),
                BaseStats = ReadStats(module.BuildPropertiesDictionary(), translations, metadata)
            };

            foreach (var ammoDefinition in definitions.Where(IsPotentialWeaponAmmo))
            {
                if (!module.CheckLoadableAmmo(ammoDefinition.Definition))
                {
                    continue;
                }

                if (Entity.Factory.CreateWithRandomEID(ammoDefinition) is not WeaponAmmo ammo)
                {
                    continue;
                }

                module.SetAmmo(ammo);
                module.UpdateAllProperties();
                item.AmmoVariants.Add(new AmmoVariant
                {
                    DefinitionName = ammoDefinition.Name,
                    DisplayName = translations.GetValueOrDefault(ammoDefinition.Name),
                    ModuleStats = ReadStats(module.BuildPropertiesDictionary(), translations, metadata),
                    AmmoStats = ReadStats(ammo.BuildPropertiesDictionary(), translations, metadata),
                    Damage = ammo.GetCleanDamages().Select(damage => new DamageValue
                    {
                        Type = damage.type.ToString(),
                        Value = damage.value
                    }).ToList()
                });
            }

            item.AnswerView = BuildAnswerView(item);
            items.Add(item);
        }

        var export = new ExportDocument
        {
            Source = "Perpetuum entity factory and initialized item properties; production recipes and recursive material totals use ProductionComponent semantics and the production_data visibility filter.",
            Items = items,
            ProductionRecipes = productionRecipes
        };

        if (dictionaryCatalog is not null)
        {
            AddLocalizedViews(export, definitions, dictionaryCatalog);
        }

        return export;
    }

    private static List<ProductionRecipe> BuildProductionRecipes(
        IReadOnlyCollection<EntityDefault> definitions,
        IReadOnlyDictionary<string, string> translations,
        IReadOnlyDictionary<int, SparkyEntityTierMetadata>? tierMetadata)
    {
        // Use the documented player-facing production_data view to apply its purchasable,
        // enabled, and visible product filter. The component IDs and amounts still come
        // from components so the server's ProductionComponent rules can calculate quantity.
        const string sql = "select c.definition as productdefinition, c.componentdefinition, c.componentamount " +
                           "from components c where exists " +
                           "(select 1 from production_data pd where pd.itemdefinition = c.definition)";

        var definitionById = definitions.ToDictionary(definition => definition.Definition);
        var groupedComponents = new Dictionary<int, List<ProductionComponent>>();
        foreach (var record in Db.Query().CommandText(sql).Execute())
        {
            var productDefinition = record.GetValue<int>("productdefinition");
            var componentDefinition = record.GetValue<int>("componentdefinition");
            if (!definitionById.TryGetValue(productDefinition, out _) ||
                !definitionById.TryGetValue(componentDefinition, out var componentDefault))
            {
                continue;
            }

            if (!groupedComponents.TryGetValue(productDefinition, out var components))
            {
                components = [];
                groupedComponents.Add(productDefinition, components);
            }

            components.Add(new ProductionComponent(componentDefault, record.GetValue<int>("componentamount")));
        }

        var recipes = new List<ProductionRecipe>();
        foreach (var entry in groupedComponents.OrderBy(entry => entry.Key))
        {
            var product = definitionById[entry.Key];
            var recipe = new ProductionRecipe
            {
                ProductDefinition = product.Definition,
                DefinitionName = product.Name,
                DisplayName = translations.GetValueOrDefault(product.Name),
                TierMetadata = GetTierMetadata(tierMetadata, product.Definition),
                OutputQuantity = product.Quantity,
                Components = entry.Value
                    .OrderBy(component => component.EntityDefault.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(component => new ProductionRecipeComponent
                    {
                        Definition = component.EntityDefault.Definition,
                        DefinitionName = component.EntityDefault.Name,
                        DisplayName = translations.GetValueOrDefault(component.EntityDefault.Name),
                        Amount = component.Amount,
                        BaseAmount = component.EffectiveAmount(1, 1)
                    })
                    .ToList()
            };

            var translatedComponents = recipe.Components.All(component => !string.IsNullOrWhiteSpace(component.DisplayName));
            if (!string.IsNullOrWhiteSpace(recipe.DisplayName) && translatedComponents)
            {
                recipe.AnswerView = new ProductionRecipeAnswerView
                {
                    OutputQuantity = recipe.OutputQuantity,
                    Components = recipe.Components.Select(component => new ProductionRecipeAnswerComponent
                    {
                        DisplayName = component.DisplayName!,
                        Amount = component.BaseAmount
                    }).ToList()
                };
            }

            recipes.Add(recipe);
        }

        var recipeByDefinition = recipes.ToDictionary(recipe => recipe.ProductDefinition);
        foreach (var recipe in recipes.Where(recipe => recipe.AnswerView is not null))
        {
            var materials = new Dictionary<int, ExpandedMaterial>();
            if (TryExpandRecipe(
                    recipe,
                    1,
                    recipeByDefinition,
                    definitionById,
                    new HashSet<int>(),
                    materials))
            {
                recipe.FullMaterialsAnswerView = new FullMaterialsAnswerView
                {
                    OutputQuantity = recipe.OutputQuantity,
                    Materials = materials.Values
                        .OrderBy(material => material.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .Select(material => new ProductionRecipeAnswerComponent
                        {
                            DisplayName = material.DisplayName,
                            Amount = material.Amount
                        })
                        .ToList()
                };
            }
        }

        return recipes;
    }

    private static SparkyEntityTierMetadata? GetTierMetadata(
        IReadOnlyDictionary<int, SparkyEntityTierMetadata>? metadataByDefinition,
        int definition)
    {
        if (metadataByDefinition is null)
        {
            return null;
        }

        return metadataByDefinition.TryGetValue(definition, out SparkyEntityTierMetadata? metadata)
            ? metadata
            : throw new InvalidDataException($"Tier metadata is missing for entity definition ID {definition}.");
    }

    private static bool TryExpandRecipe(
        ProductionRecipe recipe,
        int productionCycles,
        IReadOnlyDictionary<int, ProductionRecipe> recipeByDefinition,
        IReadOnlyDictionary<int, EntityDefault> definitionById,
        HashSet<int> expansionPath,
        IDictionary<int, ExpandedMaterial> materials)
    {
        if (recipe.OutputQuantity < 1 || recipe.AnswerView is null || !expansionPath.Add(recipe.ProductDefinition))
        {
            return false;
        }

        foreach (var component in recipe.Components)
        {
            if (!definitionById.TryGetValue(component.Definition, out var componentDefault))
            {
                expansionPath.Remove(recipe.ProductDefinition);
                return false;
            }

            var requiredAmount = new ProductionComponent(componentDefault, component.Amount)
                .EffectiveAmount(productionCycles, 1);

            if (recipeByDefinition.TryGetValue(component.Definition, out var componentRecipe))
            {
                if (componentRecipe.OutputQuantity < 1 || componentRecipe.AnswerView is null)
                {
                    expansionPath.Remove(recipe.ProductDefinition);
                    return false;
                }

                var componentCycles = (int)(((long)requiredAmount + componentRecipe.OutputQuantity - 1) /
                                            componentRecipe.OutputQuantity);
                if (!TryExpandRecipe(
                        componentRecipe,
                        componentCycles,
                        recipeByDefinition,
                        definitionById,
                        expansionPath,
                        materials))
                {
                    expansionPath.Remove(recipe.ProductDefinition);
                    return false;
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(component.DisplayName))
            {
                expansionPath.Remove(recipe.ProductDefinition);
                return false;
            }

            if (materials.TryGetValue(component.Definition, out var existing))
            {
                materials[component.Definition] = existing with { Amount = checked(existing.Amount + requiredAmount) };
            }
            else
            {
                materials.Add(component.Definition, new ExpandedMaterial(component.DisplayName, requiredAmount));
            }
        }

        expansionPath.Remove(recipe.ProductDefinition);
        return true;
    }

    private static bool IsPotentialWeaponAmmo(EntityDefault definition)
    {
        return definition.CategoryFlags.IsCategory(CategoryFlags.cf_ammo);
    }

    private static Dictionary<int, AggregateFieldMetadata> LoadAggregateMetadata(IReadOnlyDictionary<string, string> translations)
    {
        const string sql = "select id, name, formula, measurementunit, measurementmultiplier, measurementoffset, category, digits from aggregatefields";
        return Db.Query().CommandText(sql).Execute().ToDictionary(
            record => record.GetValue<int>("id"),
            record =>
            {
                var id = record.GetValue<int>("id");
                var unitKey = record.GetValue<string>("measurementunit");
                return new AggregateFieldMetadata
                {
                    Id = id,
                    EnumName = Enum.IsDefined(typeof(AggregateField), id) ? Enum.GetName(typeof(AggregateField), id) : null,
                    DatabaseName = record.GetValue<string>("name"),
                    LabelTranslationKey = $"Aggregate_unknown_{id}",
                    Label = translations.GetValueOrDefault($"Aggregate_unknown_{id}"),
                    Formula = record.GetValue<int>("formula"),
                    FormulaName = Enum.GetName(typeof(AggregateFormula), record.GetValue<int>("formula")),
                    MeasurementUnitKey = unitKey,
                    MeasurementUnit = translations.GetValueOrDefault(unitKey),
                    MeasurementMultiplier = record.GetValue<double>("measurementmultiplier"),
                    MeasurementOffset = record.GetValue<double>("measurementoffset"),
                    Category = record.GetValue<int>("category"),
                    Digits = record.GetValue<int>("digits")
                };
            });
    }

    internal static List<StatValue> ReadStats(
        IDictionary<string, object> properties,
        IReadOnlyDictionary<string, string> translations,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)
    {
        var result = new List<StatValue>();
        foreach (var entry in properties)
        {
            if (entry.Value is not IDictionary<string, object> field ||
                !field.TryGetValue("ID", out var idValue) ||
                !field.TryGetValue("value", out var statValue))
            {
                continue;
            }

            var id = Convert.ToInt32(idValue);
            metadata.TryGetValue(id, out var fieldMetadata);
            result.Add(new StatValue
            {
                FieldId = id,
                FieldEnumName = fieldMetadata?.EnumName,
                LabelTranslationKey = fieldMetadata?.LabelTranslationKey ?? $"Aggregate_unknown_{id}",
                Label = fieldMetadata?.Label,
                Value = Convert.ToDouble(statValue),
                Metadata = fieldMetadata
            });
        }

        return result.OrderBy(stat => stat.FieldId).ToList();
    }

    private static ItemAnswerView BuildAnswerView(WeaponItem item)
    {
        return new ItemAnswerView
        {
            Stats = item.BaseStats
                .Select(BuildAnswerStat)
                .Where(stat => stat is not null)
                .Cast<AnswerStat>()
                .ToList(),
            AmmoVariants = item.AmmoVariants
                .Where(ammo => !string.IsNullOrWhiteSpace(ammo.DisplayName))
                .Select(ammo => new AmmoAnswerView
                {
                    DisplayName = ammo.DisplayName!,
                    Damage = ammo.Damage.Select(damage => new AnswerDamage
                    {
                        Type = damage.Type,
                        Value = FormatNumber(damage.Value, 2)
                    }).ToList()
                })
                .ToList()
        };
    }

    private static ItemAnswerView BuildAnswerView(
        WeaponItem item,
        IReadOnlyDictionary<string, string> translations,
        int languageId)
    {
        return new ItemAnswerView
        {
            Stats = item.BaseStats
                .Select(stat => BuildAnswerStat(stat, translations, languageId))
                .Where(stat => stat is not null)
                .Cast<AnswerStat>()
                .ToList(),
            AmmoVariants = item.AmmoVariants
                .Where(ammo => translations.TryGetValue(ammo.DefinitionName, out var displayName) &&
                               !string.IsNullOrWhiteSpace(displayName))
                .Select(ammo => new AmmoAnswerView
                {
                    DisplayName = translations[ammo.DefinitionName],
                    Damage = ammo.Damage.Select(damage => new AnswerDamage
                    {
                        Type = damage.Type,
                        Value = FormatNumber(damage.Value, 2)
                    }).ToList()
                })
                .ToList()
        };
    }

    private static AnswerStat? BuildAnswerStat(StatValue stat)
    {
        return BuildAnswerStat(stat, translations: null, languageId: 0);
    }

    internal static AnswerStat? BuildAnswerStat(
        StatValue stat,
        IReadOnlyDictionary<string, string>? translations,
        int languageId)
    {
        var metadata = stat.Metadata;
        var label = translations is null
            ? stat.Label
            : translations.GetValueOrDefault(stat.LabelTranslationKey);
        if (string.IsNullOrWhiteSpace(label) && translations is not null && stat.FieldEnumName is { } enumName)
        {
            // Legacy dictionaries expose some aggregate labels under their AggregateField enum names.
            label = translations.GetValueOrDefault(enumName);
        }

        if (string.IsNullOrWhiteSpace(label) && stat.FieldEnumName is not null && translations is null)
        {
            label = HumanizeAggregateName(stat.FieldEnumName);

            // Dictionary-backed answers must use public translated labels. This fallback is
            // only for the legacy console export path that has no dictionary catalog.
            var fallbackUnit = metadata?.MeasurementUnit;
            if (string.IsNullOrWhiteSpace(fallbackUnit))
            {
                return null;
            }
        }

        if (string.IsNullOrWhiteSpace(label) || metadata is null)
        {
            return null;
        }

        var value = stat.Value * metadata.MeasurementMultiplier + metadata.MeasurementOffset;
        var unit = translations is null
            ? metadata.MeasurementUnit
            : metadata.MeasurementUnitKey is { } localizedUnitKey
                ? translations.GetValueOrDefault(localizedUnitKey)
                : null;
        if (unit == "•")
        {
            unit = null;
        }

        return new AnswerStat
        {
            FieldId = stat.FieldId,
            Label = label,
            Value = FormatNumber(value, metadata.Digits),
            Unit = string.IsNullOrWhiteSpace(unit) ? null : unit
        };
    }

    private static void AddLocalizedViews(
        ExportDocument export,
        IReadOnlyCollection<EntityDefault> definitions,
        SparkyDictionaryCatalog dictionaryCatalog)
    {
        foreach (var language in dictionaryCatalog.Languages)
        {
            foreach (var item in export.Items)
            {
                string? localizedName = dictionaryCatalog.GetTranslation(language.LanguageId, item.DefinitionName);
                string? englishName = dictionaryCatalog.GetTranslation(0, item.DefinitionName);
                item.LocalizedViews[language.LanguageId] = new SparkyLocalizedItemView
                {
                    DisplayName = localizedName ?? englishName,
                    HasLocalizedDisplayName = localizedName is not null,
                    AnswerView = BuildAnswerView(item, language.Translations, language.LanguageId)
                };
            }

            var localizedRecipes = export.ProductionRecipes.Select(recipe => new ProductionRecipe
            {
                ProductDefinition = recipe.ProductDefinition,
                DefinitionName = recipe.DefinitionName,
                DisplayName = dictionaryCatalog.GetTranslation(language.LanguageId, recipe.DefinitionName),
                OutputQuantity = recipe.OutputQuantity,
                Components = recipe.Components.Select(component => new ProductionRecipeComponent
                {
                    Definition = component.Definition,
                    DefinitionName = component.DefinitionName,
                    DisplayName = dictionaryCatalog.GetTranslation(language.LanguageId, component.DefinitionName),
                    Amount = component.Amount,
                    BaseAmount = component.BaseAmount
                }).ToList()
            }).ToList();

            foreach (var recipe in localizedRecipes)
            {
                bool completeTranslations = !string.IsNullOrWhiteSpace(recipe.DisplayName) &&
                                            recipe.Components.All(component => !string.IsNullOrWhiteSpace(component.DisplayName));
                if (completeTranslations)
                {
                    recipe.AnswerView = new ProductionRecipeAnswerView
                    {
                        OutputQuantity = recipe.OutputQuantity,
                        Components = recipe.Components.Select(component => new ProductionRecipeAnswerComponent
                        {
                            DisplayName = component.DisplayName!,
                            Amount = component.BaseAmount
                        }).ToList()
                    };
                }
            }

            var recipesByDefinition = localizedRecipes.ToDictionary(recipe => recipe.ProductDefinition);
            var definitionById = definitions.ToDictionary(definition => definition.Definition);
            foreach (var recipe in localizedRecipes.Where(recipe => recipe.AnswerView is not null))
            {
                var materials = new Dictionary<int, ExpandedMaterial>();
                if (TryExpandRecipe(
                        recipe,
                        1,
                        recipesByDefinition,
                        definitionById,
                        new HashSet<int>(),
                        materials))
                {
                    recipe.FullMaterialsAnswerView = new FullMaterialsAnswerView
                    {
                        OutputQuantity = recipe.OutputQuantity,
                        Materials = materials.Values
                            .OrderBy(material => material.DisplayName, StringComparer.OrdinalIgnoreCase)
                            .Select(material => new ProductionRecipeAnswerComponent
                            {
                                DisplayName = material.DisplayName,
                                Amount = material.Amount
                            })
                            .ToList()
                    };
                }
            }

            var localizedByDefinition = localizedRecipes.ToDictionary(recipe => recipe.DefinitionName, StringComparer.OrdinalIgnoreCase);
            foreach (var recipe in export.ProductionRecipes)
            {
                var localized = localizedByDefinition[recipe.DefinitionName];
                recipe.LocalizedViews[language.LanguageId] = new SparkyLocalizedRecipeView
                {
                    DisplayName = localized.DisplayName,
                    HasCompleteTranslations = localized.AnswerView is not null,
                    AnswerView = localized.AnswerView,
                    FullMaterialsAnswerView = localized.FullMaterialsAnswerView
                };
            }
        }
    }

    private static SparkyKnowledgeBundle BuildKnowledgeBundle(
        string gameRoot,
        string dictionaryDirectory,
        string sourceRoot,
        string loreRoot,
        string opWikiRoot)
    {
        string resolvedSourceRoot = Path.GetFullPath(sourceRoot);
        if (!Directory.Exists(resolvedSourceRoot))
        {
            throw new DirectoryNotFoundException($"Source repository root was not found: {resolvedSourceRoot}");
        }

        var dictionaryCatalog = SparkyDictionaryCatalog.Load(dictionaryDirectory);
        string sourceRevision = ReadRepositoryRevision(resolvedSourceRoot);
        var sourceCatalog = SparkyKnowledgeSourceCatalog.Load(resolvedSourceRoot);
        var knowledgeIndex = SparkyKnowledgeIndexBuilder.Build(
            resolvedSourceRoot,
            loreRoot,
            sourceCatalog,
            opWikiRoot,
            dictionaryCatalog.Languages.Select(language => language.LanguageId).ToHashSet());
        foreach (SparkyKnowledgeSourceDiagnostic diagnostic in knowledgeIndex.SourceDiagnostics)
        {
            string omitted = diagnostic.OmittedBlockCounts.Count == 0
                ? "none"
                : string.Join(", ", diagnostic.OmittedBlockCounts.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => $"{entry.Key}={entry.Value}"));
            Console.WriteLine($"Sparky source {diagnostic.SourceId} (language {diagnostic.LanguageId?.ToString(CultureInfo.InvariantCulture) ?? "neutral"}): {diagnostic.PassageCount} passages, {diagnostic.NormalizedCharacterCount} normalized characters, omitted blocks: {omitted}.");
        }
        SparkyEntityResolutionRules entityResolutionRules = SparkyEntityResolutionRules.Load(resolvedSourceRoot);
        string entityResolutionRulesPath = SparkyKnowledgeSourceCatalog.ResolveRepositoryFile(
            resolvedSourceRoot,
            "tools/sparky-entity-resolution-rules.json");
        string entityResolutionRulesHash = Hash(File.ReadAllBytes(entityResolutionRulesPath));
        using var runtime = OfflineContentRuntime.Initialize(gameRoot);
        var reader = runtime.Resolve<IEntityDefaultReader>();
        var metadata = LoadAggregateMetadata(dictionaryCatalog.English.Translations);
        var tierMetadata = SparkyEntityTierMetadataReader.Load();
        var export = BuildExport(reader, dictionaryCatalog.English.Translations, metadata, dictionaryCatalog, tierMetadata);
        var robotExport = new SparkyRobotKnowledgeBuilder().Build(
            reader,
            runtime.Resolve<IRobotTemplateRelations>(),
            runtime.Resolve<IExtensionReader>(),
            dictionaryCatalog,
            metadata,
            tierMetadata);
        var npcExport = new SparkyNpcKnowledgeBuilder().Build(reader, dictionaryCatalog, metadata);
        var extensionExport = new SparkyExtensionKnowledgeBuilder().Build(
            runtime.Resolve<IExtensionReader>(), dictionaryCatalog, metadata);
        var spawnRegions = SparkyNpcSpawnMapBuilder.Build(
            runtime.Resolve<IPresenceConfigurationReader>(),
            runtime.Resolve<IInterzonePresenceConfigurationReader>(),
            dictionaryCatalog);
        var npcLootExport = new SparkyNpcLootBuilder().Build(
            runtime.Resolve<ILootService>(),
            reader,
            dictionaryCatalog,
            npcExport.Npcs,
            spawnRegions,
            SparkyNpcSpawnMapBuilder.ReadEnabledFlocks());
        IReadOnlyList<SparkyAcquisitionSource> acquisitionSources = new SparkyItemAcquisitionBuilder().Build(
            reader,
            dictionaryCatalog,
            runtime.Resolve<IRobotTemplateReader>());
        foreach (string diagnostic in robotExport.Diagnostics)
        {
            Console.Error.WriteLine($"Sparky robot export: {diagnostic}");
        }
        foreach (string diagnostic in npcExport.Diagnostics)
        {
            Console.Error.WriteLine($"Sparky NPC export: {diagnostic}");
        }
        foreach (string diagnostic in npcLootExport.Diagnostics)
        {
            Console.Error.WriteLine($"Sparky NPC loot export: {diagnostic}");
        }
        foreach (string diagnostic in extensionExport.Diagnostics)
        {
            Console.Error.WriteLine($"Sparky extension export: {diagnostic}");
        }

        string gameContentRevision = ComputeGameContentRevision(
            export, robotExport, npcExport, npcLootExport.Tables, npcLootExport.Profiles, acquisitionSources, extensionExport.Extensions);
        DateTimeOffset builtAtUtc = DateTimeOffset.UtcNow;
        var dictionaryHashes = dictionaryCatalog.Languages.ToDictionary(language => language.LanguageId, language => language.DictionaryHash);
        var sourceHashes = knowledgeIndex.SourceHashes.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        sourceHashes["serverRepositoryCommit"] = sourceRevision;
        sourceHashes["sparkyEntityResolutionRules"] = entityResolutionRulesHash;
        string versionSeed = string.Join("|", new[]
        {
            gameContentRevision,
            sourceRevision,
            builtAtUtc.ToString("O", CultureInfo.InvariantCulture),
            string.Join("|", dictionaryHashes.OrderBy(entry => entry.Key).Select(entry => $"{entry.Key}:{entry.Value}")),
            string.Join("|", sourceHashes.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"{entry.Key}:{entry.Value}"))
        });
        var manifest = new SparkyBundleManifest(
            Hash(Encoding.UTF8.GetBytes(versionSeed))[..16],
            gameContentRevision,
            builtAtUtc,
            dictionaryHashes,
            sourceHashes,
            knowledgeIndex.KnowledgeAttributions,
            knowledgeIndex.KnowledgeLicenseNotices);

        var bundle = new SparkyKnowledgeBundle(
            SparkyKnowledgeBundle.CurrentSchemaVersion,
            manifest,
            dictionaryCatalog.ToSupportedLanguages(),
            export.Items,
            export.ProductionRecipes,
            knowledgeIndex.Passages,
            knowledgeIndex.SearchIndex with
            {
                AmbiguousAliases = SparkyAliasCatalog.Build(
                    dictionaryCatalog.ToSupportedLanguages(),
                    export.Items,
                    export.ProductionRecipes,
                    robotExport.Robots,
                    robotExport.RobotModules,
                    npcExport.Npcs,
                    extensionExport.Extensions)
            })
        {
            Robots = robotExport.Robots,
            RobotModules = robotExport.RobotModules,
            Npcs = npcExport.Npcs,
            NpcLootTables = npcLootExport.Tables,
            NpcLootProfiles = npcLootExport.Profiles,
            AcquisitionSources = acquisitionSources,
            Extensions = extensionExport.Extensions,
            SkippedRobotCount = robotExport.SkippedRobotCount,
            SkippedNpcCount = npcExport.SkippedNpcCount,
            SkippedExtensionCount = extensionExport.SkippedExtensionCount,
            EntityResolutionRules = entityResolutionRules
        };
        SparkyKnowledgeBundleValidator.Validate(bundle);
        return bundle;
    }

    private static string ReadRepositoryRevision(string sourceRoot)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = sourceRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("rev-parse");
        startInfo.ArgumentList.Add("HEAD");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidDataException("Could not start git to read the server source revision.");
        string revision = process.StandardOutput.ReadToEnd().Trim();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || revision.Length != 40 || !revision.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException($"Could not read a complete server source revision from '{sourceRoot}': {error.Trim()}");
        }

        return revision.ToLowerInvariant();
    }

    private static string Hash(byte[] value)
    {
        return Convert.ToHexString(SHA256.HashData(value));
    }

    internal static string ComputeGameContentRevision(
        ExportDocument export,
        SparkyRobotKnowledgeExport robotExport,
        SparkyNpcKnowledgeExport? npcExport = null,
        IReadOnlyList<SparkyNpcLootTable>? npcLootTables = null,
        IReadOnlyList<SparkyNpcLootProfile>? npcLootProfiles = null,
        IReadOnlyList<SparkyAcquisitionSource>? acquisitionSources = null,
        IReadOnlyList<SparkyExtensionRecord>? extensions = null)
    {
        return Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            export.Items,
            export.ProductionRecipes,
            robotExport.Robots,
            robotExport.RobotModules,
            robotExport.SkippedRobotCount,
            Npcs = npcExport?.Npcs ?? [],
            SkippedNpcCount = npcExport?.SkippedNpcCount ?? 0,
            NpcLootTables = npcLootTables ?? [],
            NpcLootProfiles = npcLootProfiles ?? [],
            AcquisitionSources = acquisitionSources ?? [],
            Extensions = extensions ?? []
        }));
    }

    internal static SparkyKnowledgeBundle ReadKnowledgeBundle(string path)
    {
        SparkyKnowledgeBundle bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<SparkyKnowledgeBundle>(File.ReadAllText(path))
                ?? throw new InvalidDataException("The input file did not contain a Sparky knowledge bundle.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The Sparky knowledge bundle is malformed or missing required tier metadata fields.", exception);
        }

        if (bundle.SchemaVersion < 5 && bundle.KnowledgePassages is not null)
        {
            bundle = bundle with
            {
                KnowledgePassages = bundle.KnowledgePassages
                    .Select(passage => passage is null
                        ? null!
                        : passage with { LanguageId = null, Authority = "curated" })
                    .ToArray()
            };
        }

        SparkyKnowledgeBundleValidator.Validate(bundle);
        return bundle;
    }

    internal static SparkyKnowledgeBundle ReadKnowledgeBundleOrLegacy(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The input export did not contain a JSON object.");
        }

        if (json.RootElement.TryGetProperty("SchemaVersion", out _) ||
            json.RootElement.TryGetProperty("schemaVersion", out _))
        {
            return ReadKnowledgeBundle(path);
        }

        var export = JsonSerializer.Deserialize<ExportDocument>(json.RootElement.GetRawText())
            ?? throw new InvalidDataException("The input export did not contain a JSON object.");
        ValidateExportDocument(export);

        string exportHash = Hash(File.ReadAllBytes(path));
        var emptyTranslations = new Dictionary<string, string>(StringComparer.Ordinal);
        string dictionaryHash = SparkyDictionaryCatalog.ComputeDictionaryHash(emptyTranslations);
        foreach (var item in export.Items)
        {
            item.LocalizedViews[0] = new SparkyLocalizedItemView
            {
                DisplayName = item.DisplayName,
                HasLocalizedDisplayName = !string.IsNullOrWhiteSpace(item.DisplayName),
                AnswerView = item.AnswerView
            };
        }

        foreach (var recipe in export.ProductionRecipes)
        {
            recipe.LocalizedViews[0] = new SparkyLocalizedRecipeView
            {
                DisplayName = recipe.DisplayName,
                HasCompleteTranslations = recipe.AnswerView is not null,
                AnswerView = recipe.AnswerView,
                FullMaterialsAnswerView = recipe.FullMaterialsAnswerView
            };
        }

        var legacyBundle = new SparkyKnowledgeBundle(
            3,
            new SparkyBundleManifest(
                $"legacy-{exportHash[..16]}",
                exportHash,
                DateTimeOffset.UtcNow,
                new Dictionary<int, string> { [0] = dictionaryHash },
                new Dictionary<string, string> { ["legacyExport"] = exportHash }),
            [new SparkySupportedLanguage(0, "English", dictionaryHash, emptyTranslations)],
            export.Items,
            export.ProductionRecipes,
            [],
            new SparkySearchIndex(
                new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal),
                SparkyAliasCatalog.Build([new SparkySupportedLanguage(0, "English", dictionaryHash, emptyTranslations)], export.Items, export.ProductionRecipes)));
        SparkyKnowledgeBundleValidator.Validate(legacyBundle);
        return legacyBundle;
    }

    private static ExportDocument ReadExportOrBundle(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The input export did not contain a JSON object.");
        }

        if (json.RootElement.TryGetProperty("SchemaVersion", out _) ||
            json.RootElement.TryGetProperty("schemaVersion", out _))
        {
            var bundle = ReadKnowledgeBundle(path);
            return new ExportDocument
            {
                Items = bundle.Items.ToList(),
                ProductionRecipes = bundle.ProductionRecipes.ToList()
            };
        }

        return JsonSerializer.Deserialize<ExportDocument>(json.RootElement.GetRawText())
            ?? throw new InvalidDataException("The input export did not contain a JSON object.");
    }

    private static void WriteJson<T>(T value, string outputFile)
    {
        var outputPath = Path.GetFullPath(outputFile);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string HumanizeAggregateName(string enumName)
    {
        var words = enumName.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select((word, index) => word.ToLowerInvariant() switch
            {
                "cpu" => "CPU",
                "pbs" => "PBS",
                "ew" => "EW",
                "ep" => "EP",
                _ => index == 0
                    ? char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()
                    : word.ToLowerInvariant()
            });

        return string.Join(' ', words);
    }

    private static string FormatNumber(double value, int digits)
    {
        var decimals = Math.Clamp(digits, 0, 15);
        var format = decimals == 0 ? "0" : $"0.{new string('#', decimals)}";
        return value.ToString(format, CultureInfo.InvariantCulture);
    }

    private static void WriteExport(ExportDocument data, string outputFile)
    {
        var outputPath = Path.GetFullPath(outputFile);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal sealed class ExportDocument
{
    public string Source { get; init; } = string.Empty;
    public List<WeaponItem> Items { get; init; } = [];
    public List<ProductionRecipe> ProductionRecipes { get; init; } = [];
}

internal sealed class ProductionRecipe
{
    public int ProductDefinition { get; init; }
    public string DefinitionName { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public SparkyEntityTierMetadata? TierMetadata { get; init; }
    public int OutputQuantity { get; init; }
    public List<ProductionRecipeComponent> Components { get; init; } = [];
    public ProductionRecipeAnswerView? AnswerView { get; set; }
    public FullMaterialsAnswerView? FullMaterialsAnswerView { get; set; }
    public Dictionary<int, SparkyLocalizedRecipeView> LocalizedViews { get; init; } = [];
}

internal sealed class ProductionRecipeComponent
{
    public int Definition { get; init; }
    public string DefinitionName { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public int Amount { get; init; }
    public int BaseAmount { get; init; }
}

internal sealed class ProductionRecipeAnswerView
{
    public int OutputQuantity { get; init; }
    public List<ProductionRecipeAnswerComponent> Components { get; init; } = [];
}

internal sealed class FullMaterialsAnswerView
{
    public int OutputQuantity { get; init; }
    public List<ProductionRecipeAnswerComponent> Materials { get; init; } = [];
}

internal sealed class ProductionRecipeAnswerComponent
{
    public string DisplayName { get; init; } = string.Empty;
    public long Amount { get; init; }
}

internal sealed record ExpandedMaterial(string DisplayName, long Amount);

internal sealed class WeaponItem
{
    public string DefinitionName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public SparkyEntityTierMetadata? TierMetadata { get; init; }
    public List<StatValue> BaseStats { get; init; } = [];
    public List<AmmoVariant> AmmoVariants { get; init; } = [];
    public ItemAnswerView AnswerView { get; set; } = new();
    public Dictionary<int, SparkyLocalizedItemView> LocalizedViews { get; init; } = [];
}

internal sealed class ItemAnswerView
{
    public List<AnswerStat> Stats { get; init; } = [];
    public List<AmmoAnswerView> AmmoVariants { get; init; } = [];
}

internal sealed class AnswerStat
{
    public int FieldId { get; init; }
    public string Label { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public string? Unit { get; init; }
}

internal sealed class AmmoAnswerView
{
    public string DisplayName { get; init; } = string.Empty;
    public List<AnswerDamage> Damage { get; init; } = [];
}

internal sealed class AnswerDamage
{
    public string Type { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

internal sealed class AmmoVariant
{
    public string DefinitionName { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public List<StatValue> ModuleStats { get; init; } = [];
    public List<StatValue> AmmoStats { get; init; } = [];
    public List<DamageValue> Damage { get; init; } = [];
}

internal sealed class StatValue
{
    public int FieldId { get; init; }
    public string? FieldEnumName { get; init; }
    public string LabelTranslationKey { get; init; } = string.Empty;
    public string? Label { get; init; }
    public double Value { get; init; }
    public AggregateFieldMetadata? Metadata { get; init; }
}

internal sealed class AggregateFieldMetadata
{
    public int Id { get; init; }
    public string? EnumName { get; init; }
    public string? DatabaseName { get; init; }
    public string LabelTranslationKey { get; init; } = string.Empty;
    public string? Label { get; init; }
    public int Formula { get; init; }
    public string? FormulaName { get; init; }
    public string? MeasurementUnitKey { get; init; }
    public string? MeasurementUnit { get; init; }
    public double MeasurementMultiplier { get; init; }
    public double MeasurementOffset { get; init; }
    public int Category { get; init; }
    public int Digits { get; init; }
}

internal sealed class DamageValue
{
    public string Type { get; init; } = string.Empty;
    public double Value { get; init; }
}
