using System.Text.RegularExpressions;
using Perpetuum.ExportedTypes;
using Perpetuum.Items;
using Perpetuum.Services.ExtensionService;

namespace Perpetuum.ItemStatsExporter;

internal sealed class SparkyExtensionKnowledgeBuilder
{
    private static readonly Regex WikiLinkPattern = new(@"\[\[(?:[^\]]*\|)?([^\]]+)\]\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MarkupPattern = new(@"'{2,5}|</?[^>]+>|\{\{[^{}]*\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BonusPlaceholderPattern = new(@"\{%BONUS[^}]*%\}", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex WhitespacePattern = new(@"[ \t]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public SparkyExtensionKnowledgeExport Build(
        IExtensionReader reader,
        SparkyDictionaryCatalog dictionaries,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)
    {
        IReadOnlyDictionary<int, ExtensionInfo> activeExtensions = reader.GetExtensions();
        ExtensionInfo[] visibleExtensions = activeExtensions.Values
            .Where(extension => extension is not null && !extension.hidden && extension.id > 0 && extension.rank > 0 &&
                                !string.IsNullOrWhiteSpace(extension.name))
            .OrderBy(extension => extension.id)
            .ToArray();
        var visibleIds = visibleExtensions.Select(extension => extension.id).ToHashSet();
        var diagnostics = new List<string>();
        var records = new List<SparkyExtensionRecord>();
        int skipped = Math.Max(0, activeExtensions.Count - visibleExtensions.Length);

        foreach (ExtensionInfo extension in visibleExtensions)
        {
            string? englishName = dictionaries.GetTranslation(0, extension.name);
            if (englishName is null)
            {
                skipped++;
                diagnostics.Add("Skipped an active visible extension because its English display name is missing from the public dictionary.");
                continue;
            }

            SparkyExtensionPrerequisite[] prerequisites = (extension.RequiredExtensions ?? [])
                .Where(required => required.id > 0 && required.id != extension.id && required.level > 0 && visibleIds.Contains(required.id))
                .GroupBy(required => required.id)
                .Select(group => new SparkyExtensionPrerequisite(group.Key, group.Max(required => required.level)))
                .OrderBy(required => required.ExtensionId)
                .ToArray();

            var localizedViews = dictionaries.Languages.ToDictionary(
                language => language.LanguageId,
                language => BuildLocalizedView(extension, language, dictionaries, metadata));
            records.Add(new SparkyExtensionRecord(extension.id, extension.name, extension.rank, prerequisites, localizedViews));
        }

        var validIds = records.Select(record => record.ExtensionId).ToHashSet();
        if (records.Any(record => record.Prerequisites.Any(required => !validIds.Contains(required.ExtensionId))))
        {
            records = records.Select(record => record with
            {
                Prerequisites = record.Prerequisites.Where(required => validIds.Contains(required.ExtensionId)).ToArray()
            }).ToList();
        }

        return new SparkyExtensionKnowledgeExport(records, skipped, diagnostics);
    }

    private static SparkyLocalizedExtensionView BuildLocalizedView(
        ExtensionInfo extension,
        SparkyDictionaryLanguage language,
        SparkyDictionaryCatalog dictionaries,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)
    {
        string? displayName = dictionaries.GetTranslation(language.LanguageId, extension.name);
        string? description = dictionaries.GetTranslation(language.LanguageId, extension.name + "_desc");
        description = CleanDescription(description);
        SparkyExtensionEffectView? effect = BuildEffect(extension, language, dictionaries, metadata);
        return new SparkyLocalizedExtensionView(displayName, description, effect);
    }

    private static SparkyExtensionEffectView? BuildEffect(
        ExtensionInfo extension,
        SparkyDictionaryLanguage language,
        SparkyDictionaryCatalog dictionaries,
        IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)
    {
        int fieldId = (int)extension.aggregateField;
        if (fieldId <= 0 || !Enum.IsDefined(typeof(AggregateField), fieldId) ||
            !metadata.TryGetValue(fieldId, out AggregateFieldMetadata? fieldMetadata) ||
            fieldMetadata.FormulaName is not { } formulaName ||
            !Enum.TryParse(formulaName, ignoreCase: false, out AggregateFormula formula) ||
            !Enum.IsDefined(formula) || fieldMetadata.Id != fieldId ||
            !double.IsFinite(extension.bonus) || !double.IsFinite(fieldMetadata.MeasurementMultiplier))
        {
            return null;
        }

        string? fieldLabel = dictionaries.GetTranslation(language.LanguageId, fieldMetadata.LabelTranslationKey);
        if (fieldLabel is null && fieldMetadata.EnumName is { } enumName)
            fieldLabel = dictionaries.GetTranslation(language.LanguageId, enumName);
        if (fieldLabel is null)
            return null;

        bool requiresUnit = !string.IsNullOrWhiteSpace(fieldMetadata.MeasurementUnitKey) &&
                            !string.Equals(fieldMetadata.MeasurementUnitKey, "•", StringComparison.Ordinal);
        string? unit = requiresUnit
            ? dictionaries.GetTranslation(language.LanguageId, fieldMetadata.MeasurementUnitKey)
            : null;
        if (requiresUnit && unit is null)
            return null;

        ItemPropertyModifier modifier = new((AggregateField)fieldId, formula, extension.bonus);
        modifier.NormalizeExtensionBonus();
        double normalizedEffect = modifier.Value;
        if (!double.IsFinite(normalizedEffect) ||
            (formula is AggregateFormula.Modifier or AggregateFormula.Inverse) && normalizedEffect <= 0)
        {
            return null;
        }

        // Translate the server-normalized effect into the field's display units. The
        // offset cancels when calculating a change from the formula's neutral baseline.
        double baseline = formula is AggregateFormula.Modifier or AggregateFormula.Inverse ? 1.0 : 0.0;
        double contribution = (normalizedEffect - baseline) * fieldMetadata.MeasurementMultiplier;
        if (!double.IsFinite(contribution))
            return null;

        return new SparkyExtensionEffectView(
            fieldId,
            formula.ToString(),
            contribution,
            formula is AggregateFormula.Modifier or AggregateFormula.Inverse ? normalizedEffect : null,
            fieldLabel,
            unit,
            Math.Clamp(fieldMetadata.Digits, 0, 15));
    }

    private static string? CleanDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        // A bonus token is a server/client formatting instruction, not player-facing
        // prose. Drop its paragraph rather than leave a dangling percent or guess value.
        string[] paragraphs = Regex.Split(description, @"\r?\n\s*\r?\n")
            .Where(paragraph => !BonusPlaceholderPattern.IsMatch(paragraph))
            .ToArray();
        string cleaned = string.Join("\n\n", paragraphs);
        cleaned = WikiLinkPattern.Replace(cleaned, "$1");
        cleaned = MarkupPattern.Replace(cleaned, string.Empty);
        cleaned = cleaned.Replace("&nbsp;", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase)
            .Replace("&lt;", "<", StringComparison.OrdinalIgnoreCase)
            .Replace("&gt;", ">", StringComparison.OrdinalIgnoreCase)
            .Replace("&quot;", "\"", StringComparison.OrdinalIgnoreCase)
            .Replace("&#39;", "'", StringComparison.OrdinalIgnoreCase);
        cleaned = string.Join('\n', cleaned.Split('\n')
            .Select(line => WhitespacePattern.Replace(line, " ").Trim())
            .Where(line => line.Length > 0));
        cleaned = Regex.Replace(cleaned, @"\n{3,}", "\n\n").Trim();
        if (cleaned.Length == 0)
            return null;
        if (cleaned.Length > 2000)
            cleaned = cleaned[..2000].TrimEnd();
        return cleaned;
    }
}
