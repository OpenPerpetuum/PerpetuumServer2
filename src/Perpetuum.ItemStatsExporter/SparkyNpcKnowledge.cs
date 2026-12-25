namespace Perpetuum.ItemStatsExporter;

internal enum SparkyNpcQuestionFocus
{
    Stats,
    Loot,
    SpawnRegions,
    CompareStats
}

internal enum SparkyItemQuestionFocus
{
    AcquisitionOrigins,
    NpcLootSources,
    HighestNpcLoot
}

internal sealed record SparkyNpcLootProfileFact(
    bool IsInterzone,
    IReadOnlyList<string> ConfiguredRegions,
    IReadOnlyList<SparkyNpcLootEntryFact> Entries);

internal sealed record SparkyNpcLootEntryFact(
    string DisplayName,
    int MinimumQuantity,
    int MaximumQuantity,
    double Probability,
    string Source,
    bool Damaged,
    bool IsRepackaged);

internal sealed record SparkyNpcAnswerFacts(
    string NpcName,
    SparkyNpcQuestionFocus Focus,
    IReadOnlyList<AnswerStat> Stats,
    IReadOnlyList<SparkyNpcLootProfileFact> LootProfiles,
    IReadOnlyList<string> SpawnRegions);

internal sealed record SparkyNpcLookupResult(
    string Status,
    SparkyNpcAnswerFacts? Facts,
    IReadOnlyList<string> Candidates);

internal sealed record SparkyItemOriginFact(
    string SourceKind,
    string? SourceName,
    string? Location,
    string? Requirement,
    int MinimumQuantity,
    int MaximumQuantity,
    double? Probability);

internal sealed record SparkyNpcDropOriginFact(
    string NpcName,
    IReadOnlyList<SparkyNpcDropProfileOriginFact> Profiles,
    bool HasAdditionalProfiles);

internal sealed record SparkyNpcDropProfileOriginFact(
    IReadOnlyList<string> ConfiguredRegions,
    int MinimumQuantity,
    int MaximumQuantity,
    double Probability,
    string LootSource,
    bool HasUnresolvedConfiguredRegion,
    bool HasAdditionalRegions);

internal sealed record SparkyItemOriginAnswerFacts(
    string ItemName,
    SparkyItemQuestionFocus Focus,
    IReadOnlyList<SparkyItemOriginFact> OtherSources,
    IReadOnlyList<SparkyNpcDropOriginFact> NpcDrops,
    string CatalogScope);

internal sealed record SparkyItemOriginLookupResult(
    string Status,
    SparkyItemOriginAnswerFacts? Facts,
    IReadOnlyList<string> Candidates);
