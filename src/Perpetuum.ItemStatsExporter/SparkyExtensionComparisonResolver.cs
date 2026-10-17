using System.Globalization;

namespace Perpetuum.ItemStatsExporter;

internal sealed class SparkyExtensionComparisonResolver : ISparkyComparisonDomainResolver
{
    public string Domain => "Extension";

    public SparkyComparisonResolution Resolve(
        SparkyComparisonRequest request,
        SparkyKnowledgeBundle bundle,
        int languageId)
    {
        SparkyExtensionRecord? first = Find(bundle, request.FirstDefinitionName);
        SparkyExtensionRecord? second = Find(bundle, request.SecondDefinitionName);
        if (first is null || second is null ||
            !first.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? firstView) ||
            !second.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? secondView) ||
            string.IsNullOrWhiteSpace(firstView.DisplayName) || string.IsNullOrWhiteSpace(secondView.DisplayName))
        {
            return Unavailable("subject_data_unavailable");
        }

        SparkyExtensionEffectView? firstEffect = firstView.Effect;
        SparkyExtensionEffectView? secondEffect = secondView.Effect;
        if (request.Direction != SparkyComparisonDirection.Unspecified && string.IsNullOrWhiteSpace(request.MetricPhrase))
        {
            return new SparkyComparisonResolution("needs_criterion", [firstView.DisplayName, secondView.DisplayName],
                null, [], null, null, null, "criterion_missing", []);
        }

        if (firstEffect is not null && secondEffect is not null && AreComparable(firstEffect, secondEffect))
        {
            AnswerStat[] firstStats = [ToStat(firstEffect)];
            AnswerStat[] secondStats = [ToStat(secondEffect)];
            return SparkyComparisonCoordinator.Compare(
                Domain,
                firstView.DisplayName,
                secondView.DisplayName,
                firstStats,
                secondStats,
                request);
        }

        if (string.IsNullOrWhiteSpace(request.MetricPhrase) && !request.CompareAllSharedFields)
        {
            return new SparkyComparisonResolution("needs_criterion", [firstView.DisplayName, secondView.DisplayName],
                null, [], null, null, null, "criterion_missing", []);
        }

        SparkyExtensionComparisonEffectFact[] effects = new[]
        {
            ToFact(firstView.DisplayName, firstEffect),
            ToFact(secondView.DisplayName, secondEffect)
        }.Where(fact => fact is not null).Cast<SparkyExtensionComparisonEffectFact>().ToArray();
        if (effects.Length > 0)
        {
            return new SparkyComparisonResolution(
                "resolved",
                [firstView.DisplayName, secondView.DisplayName],
                null,
                [],
                null,
                null,
                null,
                "extension_effects_not_directly_comparable",
                [],
                effects);
        }

        return Unavailable("effect_unavailable");
    }

    private static SparkyExtensionRecord? Find(SparkyKnowledgeBundle bundle, string definitionName) =>
        bundle.Extensions?.FirstOrDefault(extension =>
            string.Equals(extension.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase));

    private static bool AreComparable(SparkyExtensionEffectView first, SparkyExtensionEffectView second) =>
        first.AggregateFieldId == second.AggregateFieldId &&
        string.Equals(first.Formula, second.Formula, StringComparison.Ordinal) &&
        string.Equals(first.Unit?.Trim(), second.Unit?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        first.Digits == second.Digits &&
        first.NormalizedMultiplier.HasValue == second.NormalizedMultiplier.HasValue;

    private static AnswerStat ToStat(SparkyExtensionEffectView effect) => new()
    {
        FieldId = effect.AggregateFieldId,
        Label = effect.FieldLabel,
        Value = FormatNumber(effect.PerLevelContribution, effect.Digits),
        Unit = effect.Unit
    };

    private static SparkyExtensionComparisonEffectFact? ToFact(string extensionName, SparkyExtensionEffectView? effect)
    {
        if (effect is null)
            return null;
        string kind = effect.Formula switch
        {
            "Add" => "additive change",
            "Modifier" => "multiplicative change",
            "Inverse" => "inverse multiplier change",
            _ => "verified change"
        };
        return new SparkyExtensionComparisonEffectFact(
            extensionName,
            effect.FieldLabel,
            FormatNumber(effect.PerLevelContribution, effect.Digits),
            effect.Unit,
            kind,
            effect.Formula == "Inverse"
                ? "This is the normalized level-one change from the neutral baseline; higher levels use the accumulated bonus and may not scale linearly."
                : null);
    }

    private static SparkyComparisonResolution Unavailable(string category) =>
        new("unavailable", [], null, [], null, null, null, category, []);

    private static string FormatNumber(double value, int digits)
    {
        int decimals = Math.Clamp(digits, 0, 15);
        string format = decimals == 0 ? "0" : $"0.{new string('#', decimals)}";
        return value.ToString(format, CultureInfo.InvariantCulture);
    }
}
