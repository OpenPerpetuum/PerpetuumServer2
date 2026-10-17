using Perpetuum.Data;
using Perpetuum.Zones.NpcSystem.Presences;
using Perpetuum.Zones.NpcSystem.Presences.InterzonePresences;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyNpcFlockConfiguration(int FlockId, int PresenceId, int DefinitionId);

internal static class SparkyNpcSpawnMapBuilder
{
    public static IReadOnlyDictionary<int, IReadOnlyList<SparkyNpcSpawnRegion>> Build(
        IPresenceConfigurationReader directReader,
        IInterzonePresenceConfigurationReader interzoneReader,
        SparkyDictionaryCatalog dictionaries)
    {
        var zones = Db.Query().CommandText("SELECT id, name FROM zones WHERE enabled = 1")
            .Execute()
            .Select(record => new ZoneLabel(record.GetValue<int>("id"), record.GetValue<string>("name")))
            .ToArray();

        var regionsByPresence = new Dictionary<int, List<SparkyNpcSpawnRegion>>();
        foreach (ZoneLabel zone in zones)
        {
            foreach (IPresenceConfiguration presence in directReader.GetAll(zone.Id))
            {
                Add(presence.ID, CreateRegion(zone.Name, presence.Name, isInterzone: false));
            }
        }

        foreach (IPresenceConfiguration presence in interzoneReader.GetAllPresenceConfigurations())
        {
            string? zoneName = zones.FirstOrDefault(zone => zone.Id == presence.ZoneID)?.Name;
            Add(presence.ID, CreateRegion(zoneName, presence.Name, isInterzone: true));
        }

        return regionsByPresence.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<SparkyNpcSpawnRegion>)entry.Value
                .DistinctBy(region => (region.IsInterzone, string.Join("|", region.LocalizedViews.OrderBy(view => view.Key)
                    .Select(view => $"{view.Key}:{view.Value.ZoneName}:{view.Value.PresenceName}"))))
                .ToArray());

        SparkyNpcSpawnRegion CreateRegion(string? zoneKey, string? presenceKey, bool isInterzone)
        {
            var localized = dictionaries.Languages.ToDictionary(
                language => language.LanguageId,
                language => new SparkyLocalizedNpcSpawnRegionView(
                    zoneKey is null ? null : dictionaries.GetTranslation(language.LanguageId, zoneKey),
                    presenceKey is null ? null : dictionaries.GetTranslation(language.LanguageId, presenceKey)));
            return new SparkyNpcSpawnRegion(isInterzone, localized);
        }

        void Add(int presenceId, SparkyNpcSpawnRegion region)
        {
            if (!regionsByPresence.TryGetValue(presenceId, out List<SparkyNpcSpawnRegion>? regions))
            {
                regions = [];
                regionsByPresence.Add(presenceId, regions);
            }
            regions.Add(region);
        }
    }

    public static IReadOnlyList<SparkyNpcFlockConfiguration> ReadEnabledFlocks() =>
        Db.Query().CommandText("SELECT id, presenceid, definition FROM npcflock WHERE enabled = 1")
            .Execute()
            .Select(record => new SparkyNpcFlockConfiguration(
                record.GetValue<int>("id"),
                record.GetValue<int>("presenceid"),
                record.GetValue<int>("definition")))
            .ToArray();

    private sealed record ZoneLabel(int Id, string Name);
}
