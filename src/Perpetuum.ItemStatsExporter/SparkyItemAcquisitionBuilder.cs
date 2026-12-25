using System.Globalization;
using Perpetuum.Data;
using Perpetuum.EntityFramework;
using Perpetuum.ExportedTypes;
using Perpetuum.Items.Templates;
using Perpetuum.Services.MissionEngine.Missions;
using Perpetuum.Services.Relics;
using Perpetuum.Zones.Training.Reward;

namespace Perpetuum.ItemStatsExporter;

internal sealed class SparkyItemAcquisitionBuilder
{
    private const string MissionSourceFallbackKey = "mission_tab_standardmissions";
    private const string ArtifactSourceFallbackKey = "epforactivitytype_artifact";
    private const string RelicSourceFallbackKey = "def_relic";
    private const string TrainingSourceKey = "mission_rank_beginner";
    private const string ItemShopSourceKey = "window_itemshop";

    public IReadOnlyList<SparkyAcquisitionSource> Build(
        IEntityDefaultReader defaults,
        SparkyDictionaryCatalog dictionaries,
        IRobotTemplateReader robotTemplates)
    {
        EntityDefault[] allDefaults = defaults.GetAll().ToArray();
        var defaultById = allDefaults.ToDictionary(definition => definition.Definition);
        var defaultByName = allDefaults.ToDictionary(definition => definition.Name, StringComparer.OrdinalIgnoreCase);
        var rows = new List<AcquisitionRow>();
        AddMissionRewards(rows, defaultById, dictionaries);
        AddArtifactLoot(rows, defaultById, dictionaries);
        AddRelicLoot(rows, defaultById, dictionaries);
        AddIntrusionLoot(rows, defaultById);
        AddTrainingRewards(rows, defaultById, robotTemplates);
        AddItemShopOffers(rows, defaultById, defaultByName);

        return rows
            .Where(row => defaultById.TryGetValue(row.ItemDefinitionId, out EntityDefault? item) &&
                          dictionaries.GetTranslation(0, item.Name) is not null)
            .GroupBy(row => (row.SourceId, row.SourceKind, row.SourceNameKey, row.SourceFallbackKey, row.LocationKey,
                row.RequirementLabelKey, row.RequirementValue))
            .OrderBy(group => group.Key.SourceId, StringComparer.Ordinal)
            .Select(group =>
            {
                SparkyAcquisitionEntry[] entries = group.Select(row => new SparkyAcquisitionEntry(
                        defaultById[row.ItemDefinitionId].Name,
                        row.MinimumQuantity,
                        row.MaximumQuantity,
                        row.Probability,
                        row.ItemRequirementParts))
                    .OrderBy(entry => entry.ItemDefinitionName, StringComparer.Ordinal)
                    .ThenBy(entry => entry.MinimumQuantity)
                    .ThenBy(entry => entry.MaximumQuantity)
                    .ToArray();
                return new SparkyAcquisitionSource(
                    group.Key.SourceId,
                    group.Key.SourceKind,
                    group.Key.SourceNameKey,
                    group.Key.SourceFallbackKey,
                    group.Key.LocationKey,
                    group.Key.RequirementLabelKey,
                    group.Key.RequirementValue,
                    entries);
            })
            .ToArray();
    }

    private static void AddMissionRewards(
        ICollection<AcquisitionRow> rows,
        IReadOnlyDictionary<int, EntityDefault> defaults,
        SparkyDictionaryCatalog dictionaries)
    {
        // MissionReward.FromRecord uses a 0-100 integer chance. Zero skips the chance check;
        // positive values pass when NextInt(100) <= probability, so there are probability + 1
        // successful outcomes. Random-mission generated credits are not database item rewards.
        var records = Db.Query().CommandText(@"
SELECT m.id AS missionid, m.title AS missiontitle, r.definition, r.quantity, r.probability
FROM missions m
INNER JOIN missionrewards r ON r.missionid = m.id
INNER JOIN entitydefaults d ON d.definition = r.definition
WHERE m.listable = 1 AND m.behaviourtype IN (1, 2) AND d.enabled = 1 AND d.hidden = 0")
            .Execute();
        foreach (var record in records)
        {
            int definition = record.GetValue<int>("definition");
            int quantity = record.GetValue<int>("quantity");
            int configuredProbability = record.GetValue<int>("probability");
            if (!defaults.ContainsKey(definition) || quantity < 0 || configuredProbability is < 0 or > 100)
                continue;

            int missionId = record.GetValue<int>("missionid");
            string? titleKey = record.GetValue<string>("missiontitle");
            string? sourceKey = dictionaries.GetTranslation(0, titleKey) is null
                ? null
                : titleKey;
            double probability = configuredProbability == 0
                ? 1d
                : Math.Min(configuredProbability + 1, 100) / 100d;
            rows.Add(new AcquisitionRow(
                $"mission-{missionId}", "mission", sourceKey, sourceKey is null ? MissionSourceFallbackKey : null,
                null, null, null, definition, quantity, quantity, probability));
        }
    }

    private static void AddArtifactLoot(
        ICollection<AcquisitionRow> rows,
        IReadOnlyDictionary<int, EntityDefault> defaults,
        SparkyDictionaryCatalog dictionaries)
    {
        var records = Db.Query().CommandText(@"
SELECT al.artifacttype, al.definition, al.minquantity, al.maxquantity, al.chance, at.name AS artifactname
FROM artifactloot al
INNER JOIN artifacttypes at ON at.id = al.artifacttype
WHERE al.maxquantity >= al.minquantity AND al.chance > 0")
            .Execute();
        foreach (var record in records)
        {
            int itemId = record.GetValue<int>("definition");
            int min = record.GetValue<int>("minquantity");
            int max = record.GetValue<int>("maxquantity");
            double chance = record.GetValue<double>("chance");
            if (!defaults.ContainsKey(itemId) || min < 0 || max < min || !ValidChance(chance))
                continue;

            int artifactType = record.GetValue<int>("artifacttype");
            string? sourceKey = record.GetValue<string>("artifactname");
            if (dictionaries.GetTranslation(0, sourceKey) is null)
                sourceKey = null;
            rows.Add(new AcquisitionRow(
                $"artifact-{artifactType}", "artifact", sourceKey,
                sourceKey is null ? ArtifactSourceFallbackKey : null, null, null, null,
                itemId, min, max, chance));
        }
    }

    private static void AddRelicLoot(
        ICollection<AcquisitionRow> rows,
        IReadOnlyDictionary<int, EntityDefault> defaults,
        SparkyDictionaryCatalog dictionaries)
    {
        var records = Db.Query().CommandText(@"
SELECT rl.relictypeid, rt.name AS relicname, rl.definition, rl.minquantity, rl.maxquantity, rl.chance
FROM relicloot rl
INNER JOIN relictypes rt ON rt.id = rl.relictypeid
WHERE rl.maxquantity >= rl.minquantity AND rl.chance > 0")
            .Execute();
        foreach (var record in records)
        {
            int itemId = record.GetValue<int>("definition");
            int min = record.GetValue<int>("minquantity");
            int max = record.GetValue<int>("maxquantity");
            double chance = Convert.ToDouble(record.GetValue<decimal>("chance"), CultureInfo.InvariantCulture);
            if (!defaults.ContainsKey(itemId) || min < 0 || max < min || !ValidChance(chance))
                continue;

            int relicType = record.GetValue<int>("relictypeid");
            string? sourceKey = record.GetValue<string>("relicname");
            if (dictionaries.GetTranslation(0, sourceKey) is null)
                sourceKey = null;
            rows.Add(new AcquisitionRow(
                $"relic-{relicType}", "relic", sourceKey,
                sourceKey is null ? RelicSourceFallbackKey : null, null, null, null,
                itemId, min, max, chance));
        }
    }

    private static void AddIntrusionLoot(ICollection<AcquisitionRow> rows, IReadOnlyDictionary<int, EntityDefault> defaults)
    {
        var records = Db.Query().CommandText(@"
SELECT sitedefinition, sapdefinition, itemdefinition, minquantity, maxquantity,
       minstabilitythreshold, maxstabilitythreshold, probability
FROM intrusionloot
WHERE maxquantity >= minquantity AND maxstabilitythreshold >= minstabilitythreshold AND probability > 0")
            .Execute();
        foreach (var record in records)
        {
            int siteId = record.GetValue<int>("sitedefinition");
            int sapId = record.GetValue<int>("sapdefinition");
            int itemId = record.GetValue<int>("itemdefinition");
            int min = record.GetValue<int>("minquantity");
            int max = record.GetValue<int>("maxquantity");
            double chance = record.GetValue<double>("probability");
            if (!defaults.TryGetValue(siteId, out EntityDefault? site) ||
                !defaults.TryGetValue(sapId, out EntityDefault? sap) || !defaults.ContainsKey(itemId) ||
                min < 0 || max < min || !ValidChance(chance))
                continue;

            int minimumStability = record.GetValue<int>("minstabilitythreshold");
            int maximumStability = record.GetValue<int>("maxstabilitythreshold");
            rows.Add(new AcquisitionRow(
                $"intrusion-{siteId}-{sapId}-{minimumStability}-{maximumStability}",
                "intrusion", sap.Name, null, site.Name, "entityinfo_stability",
                $"{minimumStability.ToString(CultureInfo.InvariantCulture)}–{maximumStability.ToString(CultureInfo.InvariantCulture)}",
                itemId, min, max, chance));
        }
    }

    private static void AddTrainingRewards(
        ICollection<AcquisitionRow> rows,
        IReadOnlyDictionary<int, EntityDefault> defaults,
        IRobotTemplateReader robotTemplates)
    {
        // Reuse the server repository so template-specific and race-specific records are retained.
        var repository = new TrainingRewardRepository(robotTemplates);
        foreach (TrainingReward reward in repository.GetAllRewards())
        {
            if (!defaults.ContainsKey(reward.Item.Definition) || reward.Item.Quantity < 0)
                continue;

            string templateKey = reward.RobotTemplate is null
                ? "all"
                : reward.RobotTemplate.ID.ToString(CultureInfo.InvariantCulture);
            string id = $"training-{reward.Level}-{reward.RaceId}-{templateKey}";
            rows.Add(new AcquisitionRow(
                id, "training", TrainingSourceKey, null, null, "mission_rank",
                reward.Level.ToString(CultureInfo.InvariantCulture),
                reward.Item.Definition, reward.Item.Quantity, reward.Item.Quantity, null));
        }
    }

    private static void AddItemShopOffers(
        ICollection<AcquisitionRow> rows,
        IReadOnlyDictionary<int, EntityDefault> defaults,
        IReadOnlyDictionary<string, EntityDefault> defaultsByName)
    {
        var records = Db.Query().CommandText(@"
SELECT its.id AS offerid, its.presetid, its.targetdefinition, its.targetamount,
       its.credit, its.standing, its.tmcoin, its.icscoin, its.asicoin, its.unicoin,
       sl.locationeid, locationdefault.definitionname AS locationname
FROM itemshop its
INNER JOIN itemshoplocations sl ON sl.presetid = its.presetid
INNER JOIN entitydefaults d ON d.definition = its.targetdefinition
LEFT JOIN entities locationentity ON locationentity.eid = sl.locationeid
LEFT JOIN entitydefaults locationdefault ON locationdefault.definition = locationentity.definition
WHERE d.enabled = 1 AND d.hidden = 0")
            .Execute();
        foreach (var record in records)
        {
            int itemId = record.GetValue<int>("targetdefinition");
            int quantity = record.GetValue<int>("targetamount");
            if (!defaults.ContainsKey(itemId) || quantity < 0)
                continue;

            int offerId = record.GetValue<int>("offerid");
            int presetId = record.GetValue<int>("presetid");
            long locationEid = record.GetValue<long>("locationeid");
            string? locationKey = record.GetValue<string?>("locationname");
            if (locationKey is not null && !defaultsByName.ContainsKey(locationKey))
                locationKey = null;

            var requirementParts = new List<SparkyAcquisitionRequirementPart>();
            double? credit = record.GetValue<double?>("credit");
            if (credit is double creditValue && double.IsFinite(creditValue) && creditValue > 0)
            {
                requirementParts.Add(new SparkyAcquisitionRequirementPart(
                    "trade_currency", creditValue.ToString("0.##", CultureInfo.InvariantCulture)));
            }

            AddCoinRequirement(requirementParts, record.GetValue<int?>("tmcoin"), DefinitionNames.TM_MISSION_COIN, defaultsByName);
            AddCoinRequirement(requirementParts, record.GetValue<int?>("icscoin"), DefinitionNames.ICS_MISSION_COIN, defaultsByName);
            AddCoinRequirement(requirementParts, record.GetValue<int?>("asicoin"), DefinitionNames.ASI_MISSION_COIN, defaultsByName);
            AddCoinRequirement(requirementParts, record.GetValue<int?>("unicoin"), DefinitionNames.UNIVERSAL_MISSION_COIN, defaultsByName);

            double? standing = record.GetValue<double?>("standing");
            if (standing is double standingValue && double.IsFinite(standingValue))
            {
                requirementParts.Add(new SparkyAcquisitionRequirementPart(
                    "characterprofile_standing", standingValue.ToString("0.##", CultureInfo.InvariantCulture)));
            }

            rows.Add(new AcquisitionRow(
                $"item-shop-{presetId}-{locationEid}-{offerId}", "item_shop", ItemShopSourceKey, null,
                locationKey, null, null, itemId, quantity, quantity, null,
                requirementParts.Count == 0 ? null : requirementParts));
        }
    }

    private static void AddCoinRequirement(
        ICollection<SparkyAcquisitionRequirementPart> parts,
        int? amount,
        string definitionName,
        IReadOnlyDictionary<string, EntityDefault> defaultsByName)
    {
        if (amount is not > 0 || !defaultsByName.TryGetValue(definitionName, out EntityDefault? coin))
            return;
        parts.Add(new SparkyAcquisitionRequirementPart(coin.Name, amount.Value.ToString(CultureInfo.InvariantCulture)));
    }

    private static bool ValidChance(double chance) => double.IsFinite(chance) && chance is >= 0 and <= 1;

    private sealed record AcquisitionRow(
        string SourceId,
        string SourceKind,
        string? SourceNameKey,
        string? SourceFallbackKey,
        string? LocationKey,
        string? RequirementLabelKey,
        string? RequirementValue,
        int ItemDefinitionId,
        int MinimumQuantity,
        int MaximumQuantity,
        double? Probability,
        IReadOnlyList<SparkyAcquisitionRequirementPart>? ItemRequirementParts = null);
}
