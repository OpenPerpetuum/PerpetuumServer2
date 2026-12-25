using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyKnowledgeBundleValidatorTests
{
    [Fact]
    public void SchemaOneWithEmptyRobotSections_RemainsValidForRollback()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 1);

        SparkyKnowledgeBundleValidator.Validate(bundle);
    }

    [Fact]
    public void SchemaOneJsonWithoutRobotProperties_DeserializesForRollback()
    {
        using JsonDocument original = JsonDocument.Parse(JsonSerializer.Serialize(CreateBundle(schemaVersion: 1)));
        JsonObject legacyJson = JsonNode.Parse(original.RootElement.GetRawText())!.AsObject();
        legacyJson.Remove("Robots");
        legacyJson.Remove("RobotModules");
        legacyJson.Remove("SkippedRobotCount");

        SparkyKnowledgeBundle bundle = JsonSerializer.Deserialize<SparkyKnowledgeBundle>(legacyJson.ToJsonString())!;

        Assert.Empty(bundle.Robots);
        Assert.Empty(bundle.RobotModules);
        SparkyKnowledgeBundleValidator.Validate(bundle);
    }

    [Fact]
    public void SchemaOneWithRobotData_IsRejected()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 1) with
        {
            Robots = [CreateRobot("def_robot", "Sample robot")]
        };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => SparkyKnowledgeBundleValidator.Validate(bundle));

        Assert.Contains("schema 1", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SchemaTwoWithRobotAndModuleData_IsValid()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "Sample robot")],
            RobotModules = [CreateModule("def_module", "Sample module")]
        };

        SparkyKnowledgeBundleValidator.Validate(bundle);
    }

    [Fact]
    public void SchemaThreePersistsLaserModuleCategory()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 3) with
        {
            RobotModules = [CreateModule("def_laser", "Sample laser") with { IsLaser = true }]
        };

        SparkyKnowledgeBundleValidator.Validate(bundle);
        SparkyKnowledgeBundle roundTripped = JsonSerializer.Deserialize<SparkyKnowledgeBundle>(
            JsonSerializer.Serialize(bundle))!;

        Assert.Equal(true, roundTripped.RobotModules[0].IsLaser);
        SparkyKnowledgeBundleValidator.Validate(roundTripped);
    }

    [Fact]
    public void SchemaThreeRequiresExplicitModuleCategory()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 3) with
        {
            RobotModules = [CreateModule("def_module", "Sample module")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRoundTripPreservesNullableAndUnmappedTierValues()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle() with
        {
            Items = [CreateItem(new SparkyEntityTierMetadata { TierType = 99, TierLevel = 99 })],
            Robots = [CreateRobot("def_robot", "Sample robot") with
            {
                TierMetadata = new SparkyEntityTierMetadata { TierType = 2, TierLevel = null }
            }]
        };

        SparkyKnowledgeBundleValidator.Validate(bundle);
        SparkyKnowledgeBundle roundTripped = JsonSerializer.Deserialize<SparkyKnowledgeBundle>(
            JsonSerializer.Serialize(bundle))!;

        Assert.Equal(99, roundTripped.Items[0].TierMetadata!.TierType);
        Assert.Equal(99, roundTripped.Items[0].TierMetadata!.TierLevel);
        Assert.Equal(2, roundTripped.Robots[0].TierMetadata!.TierType);
        Assert.Null(roundTripped.Robots[0].TierMetadata!.TierLevel);
        Assert.Null(roundTripped.EntityResolutionRules!.FindTierRule(SparkyEntityKind.Item, 99, 99));
        SparkyKnowledgeBundleValidator.Validate(roundTripped);
    }

    [Fact]
    public void SchemaFourBundleLoadsLegacyPassagesAsLanguageNeutralCuratedEvidence()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle();
        SparkyKnowledgePassage passage = Passage("fixture-source", new string('A', 40), "Legacy curated evidence.");
        bundle = bundle with
        {
            KnowledgePassages = [passage],
            SearchIndex = SparkyKnowledgeIndexBuilder.BuildSearchIndex([passage])
        };
        string path = WriteBundle(JsonSerializer.Serialize(bundle));

        try
        {
            SparkyKnowledgeBundle loaded = Program.ReadKnowledgeBundle(path);

            Assert.Null(ReadProperty(loaded.KnowledgePassages[0], "LanguageId"));
            Assert.Equal("curated", ReadProperty(loaded.KnowledgePassages[0], "Authority"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SchemaFiveAcceptsLocalizedOpwikiAndLanguageNeutralCuratedPassages()
    {
        string path = WriteBundle(CreateSchemaFiveJson().ToJsonString());

        try
        {
            SparkyKnowledgeBundle bundle = Program.ReadKnowledgeBundle(path);

            Assert.Equal(5, bundle.SchemaVersion);
            Assert.Equal(0, ReadProperty(bundle.KnowledgePassages[0], "LanguageId"));
            Assert.Equal(2, ReadProperty(bundle.KnowledgePassages[1], "LanguageId"));
            Assert.Equal("opwiki", ReadProperty(bundle.KnowledgePassages[0], "Authority"));
            Assert.Equal("curated", ReadProperty(bundle.KnowledgePassages[2], "Authority"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SchemaFiveRejectsOpwikiPassagesForUnknownLocale()
    {
        AssertInvalidSchemaFive(json => json["KnowledgePassages"]!.AsArray()[0]!["LanguageId"] = 99);
    }

    [Fact]
    public void SchemaFiveRequiresExplicitLanguageForOpwikiPassages()
    {
        AssertInvalidSchemaFive(json => json["KnowledgePassages"]!.AsArray()[0]!["LanguageId"] = null);
    }

    [Fact]
    public void SchemaFiveRejectsUnsupportedPassageAuthority()
    {
        AssertInvalidSchemaFive(json => json["KnowledgePassages"]!.AsArray()[0]!["Authority"] = "unreviewed");
    }

    [Fact]
    public void SchemaFiveRejectsAttributionsWithoutMatchingSourceHash()
    {
        AssertInvalidSchemaFive(json => json["Manifest"]!["KnowledgeAttributions"]!.AsArray()[0]!["SourceId"] = "unhashed-source");
    }

    [Fact]
    public void SchemaFiveRejectsAttributionsWithoutMatchingLicenseNotice()
    {
        AssertInvalidSchemaFive(json => json["Manifest"]!["KnowledgeAttributions"]!.AsArray()[0]!["LicenseId"] = "MIT");
    }

    [Fact]
    public void SchemaFiveRejectsTraversalInAttributionPath()
    {
        AssertInvalidSchemaFive(json => json["Manifest"]!["KnowledgeAttributions"]!.AsArray()[0]!["RelativePath"] = "../../outside.md");
    }

    [Fact]
    public void SchemaFiveRejectsInvalidPassageHashes()
    {
        AssertInvalidSchemaFive(json => json["KnowledgePassages"]!.AsArray()[0]!["Sha256"] = "not-a-hash");
    }

    [Fact]
    public void SchemaFourRequiresEntityResolutionRules()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle() with { EntityResolutionRules = null };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRequiresTierMetadataOnItems()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle() with { Items = [CreateItem(null)] };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRequiresTierMetadataOnRecipes()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle() with { ProductionRecipes = [CreateRecipe(null)] };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRejectsDuplicateRecipeDefinitionNames()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle();
        bundle = bundle with
        {
            ProductionRecipes =
            [
                CreateRecipe(new SparkyEntityTierMetadata { TierType = 1, TierLevel = 1 }),
                CreateRecipe(new SparkyEntityTierMetadata { TierType = 1, TierLevel = 1 }, "DEF_SAMPLE_RECIPE")
            ]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRequiresTierMetadataOnRobots()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle() with
        {
            Robots = [CreateRobot("def_robot", "Sample robot")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRequiresTierMetadataOnRobotModules()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle() with
        {
            RobotModules = [CreateModule("def_module", "Sample module")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourRejectsAliasesThatMapToDifferentPairs()
    {
        SparkyKnowledgeBundle bundle = CreateSchemaFourBundle();
        SparkyEntityResolutionRules rules = bundle.EntityResolutionRules!;
        SparkyEntityTierRule t1 = Assert.Single(rules.TierRules, rule => rule.CanonicalLabel == "T1");
        var t1Aliases = new Dictionary<int, IReadOnlyList<string>>(t1.AliasesByLanguage)
        {
            [0] = [.. t1.AliasesByLanguage[0], "damaged"]
        };
        bundle = bundle with
        {
            EntityResolutionRules = rules with
            {
                TierRules = rules.TierRules.Select(rule => rule == t1
                    ? rule with { AliasesByLanguage = t1Aliases }
                    : rule).ToArray()
            }
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void SchemaFourJsonWithOmittedNullableTierPropertyFailsAsInvalidBundle()
    {
        JsonObject json = JsonNode.Parse(JsonSerializer.Serialize(CreateSchemaFourBundle()))!.AsObject();
        json["Items"]!.AsArray()[0]!["TierMetadata"]!.AsObject().Remove("TierLevel");
        string path = Path.Combine(Path.GetTempPath(), "sparky-schema4-" + Guid.NewGuid().ToString("N") + ".json");

        try
        {
            File.WriteAllText(path, json.ToJsonString());

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Program.ReadKnowledgeBundle(path));

            Assert.Contains("tier", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LegacyFlatExportLoadsAsSchemaThree()
    {
        string path = Path.Combine(Path.GetTempPath(), "sparky-legacy-" + Guid.NewGuid().ToString("N") + ".json");

        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new ExportDocument()));

            SparkyKnowledgeBundle bundle = Program.ReadKnowledgeBundleOrLegacy(path);

            Assert.Equal(3, bundle.SchemaVersion);
            Assert.Null(bundle.EntityResolutionRules);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SchemaTwoWithDanglingCompatibilityReference_IsRejected()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "Sample robot", compatibilityModule: "def_missing_module")]
        };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => SparkyKnowledgeBundleValidator.Validate(bundle));

        Assert.Contains("compatibility", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RobotAndModuleAliasCollision_MustBePersisted()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "Shared name")],
            RobotModules = [CreateModule("def_module", "Shared name")]
        };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => SparkyKnowledgeBundleValidator.Validate(bundle));

        Assert.Contains("alias", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DuplicateRobotDefinition_IsRejected()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "Sample robot"), CreateRobot("DEF_ROBOT", "Other robot")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void MissingLocalizedRobotLanguageView_IsRejected()
    {
        SparkyRobotRecord robot = CreateRobot("def_robot", "Sample robot") with
        {
            LocalizedViews = new Dictionary<int, SparkyLocalizedRobotView>()
        };
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with { Robots = [robot] };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void NonFiniteAssembledStat_IsRejected()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "Sample robot", assembledStatValue: "NaN")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void DuplicateCompatibilitySlots_AreRejected()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "Sample robot", "def_module", [1, 1])],
            RobotModules = [CreateModule("def_module", "Sample module")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void RawDefinitionKeyInLocalizedRobotName_IsRejected()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(schemaVersion: 2) with
        {
            Robots = [CreateRobot("def_robot", "def_robot")]
        };

        Assert.Throws<InvalidDataException>(() => SparkyKnowledgeBundleValidator.Validate(bundle));
    }

    [Fact]
    public void GameContentRevision_ChangesWhenRobotKnowledgeChanges()
    {
        var export = new ExportDocument();
        var emptyRobotExport = new SparkyRobotKnowledgeExport([], [], 0, []);
        var populatedRobotExport = emptyRobotExport with
        {
            Robots = [CreateRobot("def_robot", "Sample robot")]
        };

        string before = Program.ComputeGameContentRevision(export, emptyRobotExport);
        string after = Program.ComputeGameContentRevision(export, populatedRobotExport);

        Assert.NotEqual(before, after);
    }

    private static JsonObject CreateSchemaFiveJson()
    {
        var englishTranslations = new Dictionary<string, string>(StringComparer.Ordinal);
        var germanTranslations = new Dictionary<string, string>(StringComparer.Ordinal);
        string englishHash = SparkyDictionaryCatalog.ComputeDictionaryHash(englishTranslations);
        string germanHash = SparkyDictionaryCatalog.ComputeDictionaryHash(germanTranslations);
        var languages = new[]
        {
            new SparkySupportedLanguage(0, "English", englishHash, englishTranslations),
            new SparkySupportedLanguage(2, "German", germanHash, germanTranslations)
        };
        var sourceHashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fixture-source"] = new string('A', 40),
            ["sparkyEntityResolutionRules"] = new string('C', 64),
            ["opwiki-faq"] = new string('D', 64)
        };
        SparkyKnowledgePassage[] passages =
        [
            Passage("opwiki-faq", new string('D', 64), "The FAQ explains the game for new agents."),
            Passage("opwiki-faq", new string('D', 64), "Die FAQ erklärt neuen Agenten das Spiel."),
            Passage("fixture-source", new string('A', 40), "Curated server mechanics are language-neutral.")
        ];
        var manifest = new SparkyBundleManifest(
            "schema-five-fixture",
            new string('B', 64),
            DateTimeOffset.UtcNow,
            new Dictionary<int, string> { [0] = englishHash, [2] = germanHash },
            sourceHashes);
        var bundle = new SparkyKnowledgeBundle(
            5,
            manifest,
            languages,
            [],
            [],
            passages,
            SparkyKnowledgeIndexBuilder.BuildSearchIndex(passages))
        {
            EntityResolutionRules = SparkyEntityResolutionRules.Load(TestRepositoryRoot)
        };

        JsonObject json = JsonNode.Parse(JsonSerializer.Serialize(bundle))!.AsObject();
        JsonArray passageNodes = json["KnowledgePassages"]!.AsArray();
        passageNodes[0]!["LanguageId"] = 0;
        passageNodes[0]!["Authority"] = "opwiki";
        passageNodes[1]!["LanguageId"] = 2;
        passageNodes[1]!["Authority"] = "opwiki";
        passageNodes[2]!["LanguageId"] = null;
        passageNodes[2]!["Authority"] = "curated";
        json["Manifest"]!["KnowledgeAttributions"] = new JsonArray
        {
            new JsonObject
            {
                ["SourceId"] = "opwiki-faq",
                ["RepositoryId"] = "openperpetuum/opwiki",
                ["RelativePath"] = "content/features/FAQ.md",
                ["LicenseId"] = "Apache-2.0",
                ["AttributionText"] = "OpenPerpetuum Wiki contributors",
                ["RepositoryRevision"] = null
            }
        };
        json["Manifest"]!["KnowledgeLicenseNotices"] = new JsonArray
        {
            new JsonObject
            {
                ["LicenseId"] = "Apache-2.0",
                ["Text"] = "Apache License, Version 2.0. This notice accompanies the source material."
            }
        };
        return json;
    }

    private static SparkyKnowledgePassage Passage(string sourceId, string revision, string text) => new(
        sourceId,
        "mechanics",
        revision,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))),
        text);

    private static void AssertInvalidSchemaFive(Action<JsonObject> mutate)
    {
        JsonObject json = CreateSchemaFiveJson();
        mutate(json);
        string path = WriteBundle(json.ToJsonString());

        try
        {
            Assert.Throws<InvalidDataException>(() => Program.ReadKnowledgeBundle(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteBundle(string content)
    {
        string path = Path.Combine(Path.GetTempPath(), "sparky-schema-five-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, content);
        return path;
    }

    private static object? ReadProperty(object instance, string propertyName)
    {
        PropertyInfo? property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(property);
        return property!.GetValue(instance);
    }

    private static SparkyKnowledgeBundle CreateBundle(int schemaVersion)
    {
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        string dictionaryHash = SparkyDictionaryCatalog.ComputeDictionaryHash(translations);
        var language = new SparkySupportedLanguage(0, "English", dictionaryHash, translations);
        var manifest = new SparkyBundleManifest(
            "bundle-version",
            new string('B', 64),
            DateTimeOffset.UtcNow,
            new Dictionary<int, string> { [0] = dictionaryHash },
            new Dictionary<string, string> { ["fixture-source"] = new string('A', 40) });
        return new SparkyKnowledgeBundle(
            schemaVersion,
            manifest,
            [language],
            [],
            [],
            [],
            new SparkySearchIndex(
                new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal),
                []));
    }

    private static SparkyKnowledgeBundle CreateSchemaFourBundle()
    {
        SparkyKnowledgeBundle bundle = CreateBundle(4);
        var sourceHashes = new Dictionary<string, string>(bundle.Manifest.SourceHashes, StringComparer.Ordinal)
        {
            ["sparkyEntityResolutionRules"] = new string('C', 64)
        };
        return bundle with
        {
            Manifest = bundle.Manifest with { SourceHashes = sourceHashes },
            Items = [CreateItem(new SparkyEntityTierMetadata { TierType = 1, TierLevel = 1 })],
            ProductionRecipes = [CreateRecipe(new SparkyEntityTierMetadata { TierType = 1, TierLevel = 1 })],
            Robots = [CreateRobot("def_robot", "Sample robot") with
            {
                TierMetadata = new SparkyEntityTierMetadata { TierType = 1, TierLevel = 1 }
            }],
            RobotModules = [CreateModule("def_module", "Sample module") with
            {
                IsLaser = false,
                TierMetadata = new SparkyEntityTierMetadata { TierType = 1, TierLevel = 1 }
            }],
            EntityResolutionRules = SparkyEntityResolutionRules.Load(TestRepositoryRoot)
        };
    }

    private static WeaponItem CreateItem(SparkyEntityTierMetadata? tierMetadata) => new()
    {
        DefinitionName = "def_sample_item",
        DisplayName = "Sample item",
        TierMetadata = tierMetadata,
        LocalizedViews = new Dictionary<int, SparkyLocalizedItemView>
        {
            [0] = new() { DisplayName = "Sample item", HasLocalizedDisplayName = true }
        }
    };

    private static ProductionRecipe CreateRecipe(SparkyEntityTierMetadata? tierMetadata, string definitionName = "def_sample_recipe") => new()
    {
        ProductDefinition = 40,
        DefinitionName = definitionName,
        DisplayName = "Sample recipe",
        TierMetadata = tierMetadata,
        LocalizedViews = new Dictionary<int, SparkyLocalizedRecipeView>
        {
            [0] = new() { DisplayName = "Sample recipe" }
        }
    };

    private static string TestRepositoryRoot
    {
        get
        {
            DirectoryInfo? current = new(AppContext.BaseDirectory);
            while (current is not null && !File.Exists(Path.Combine(current.FullName, "tools", "sparky-entity-resolution-rules.json")))
            {
                current = current.Parent;
            }

            return current?.FullName ?? throw new DirectoryNotFoundException("Could not locate the repository root.");
        }
    }

    private static SparkyRobotRecord CreateRobot(
        string definitionName,
        string displayName,
        string? compatibilityModule = null,
        IReadOnlyList<int>? eligibleSlots = null,
        string? assembledStatValue = null)
    {
        var component = new SparkyLocalizedRobotComponentView(
            "def_robot_head",
            "Robot head",
            [],
            1);
        var localizedView = new SparkyLocalizedRobotView(
            displayName,
            assembledStatValue is null
                ? []
                : [new AnswerStat { FieldId = 10, Label = "Mass", Value = assembledStatValue, Unit = "kg" }],
            [component],
            []);
        IReadOnlyList<SparkyRobotCompatibility> compatibility = compatibilityModule is null
            ? []
            : [new SparkyRobotCompatibility("def_robot_head", compatibilityModule, eligibleSlots ?? [1])];
        return new SparkyRobotRecord(
            definitionName,
            ["def_robot_head"],
            compatibility,
            [],
            new Dictionary<int, SparkyLocalizedRobotView> { [0] = localizedView });
    }

    private static SparkyRobotModuleRecord CreateModule(string definitionName, string displayName)
    {
        return new SparkyRobotModuleRecord(
            definitionName,
            new Dictionary<int, SparkyLocalizedRobotModuleView>
            {
                [0] = new SparkyLocalizedRobotModuleView(displayName, [], false)
            });
    }
}
