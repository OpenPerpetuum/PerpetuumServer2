namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyExtensionRecord(
    int ExtensionId,
    string DefinitionName,
    int Rank,
    IReadOnlyList<SparkyExtensionPrerequisite> Prerequisites,
    IReadOnlyDictionary<int, SparkyLocalizedExtensionView> LocalizedViews);

internal sealed record SparkyExtensionPrerequisite(int ExtensionId, int RequiredLevel);

internal sealed record SparkyLocalizedExtensionView(
    string? DisplayName,
    string? Description,
    SparkyExtensionEffectView? Effect);

internal sealed record SparkyExtensionEffectView(
    int AggregateFieldId,
    string Formula,
    double PerLevelContribution,
    double? NormalizedMultiplier,
    string FieldLabel,
    string? Unit,
    int Digits);

internal enum SparkyExtensionQuestionFocus
{
    Details,
    Effect,
    Prerequisites,
    Compare
}

internal sealed record SparkyExtensionAnswerFacts(
    string ExtensionName,
    SparkyExtensionQuestionFocus Focus,
    int Rank,
    string? Description,
    SparkyExtensionEffectFact? Effect,
    IReadOnlyList<SparkyExtensionPrerequisiteFact> Prerequisites,
    bool PrerequisiteListIncomplete = false);

internal sealed record SparkyExtensionEffectFact(
    string FieldLabel,
    string PerLevelChange,
    string? Unit,
    string EffectKind,
    string? ScalingNote);

internal sealed record SparkyExtensionPrerequisiteFact(string ExtensionName, int RequiredLevel);

internal sealed record SparkyExtensionComparisonEffectFact(
    string ExtensionName,
    string FieldLabel,
    string PerLevelChange,
    string? Unit,
    string EffectKind,
    string? ScalingNote);

internal sealed record SparkyExtensionKnowledgeExport(
    IReadOnlyList<SparkyExtensionRecord> Extensions,
    int SkippedExtensionCount,
    IReadOnlyList<string> Diagnostics);

internal sealed record SparkyExtensionLookupResult(
    string Status,
    SparkyExtensionAnswerFacts? Facts,
    IReadOnlyList<string> Candidates);
