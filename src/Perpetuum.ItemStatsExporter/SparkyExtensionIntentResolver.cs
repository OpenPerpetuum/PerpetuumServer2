using System.Text.RegularExpressions;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyExtensionIntentResolver
{
    private static readonly Regex ExtensionCuePattern = new(
        @"\b(?:extension|extensions|prerequisite|prerequisites|requires|required\s+before|per\s+level|each\s+level|what\s+does\s+.+\s+do|which\s+extension|what\s+extension|effect|bonus|improves?|affects?|increases?|reduces?|verringert|erhöht|voraussetzung\w*|erweiterung\w*|pro\s+stufe|jede\s+stufe|pré-requisito\w*|extensão\w*|por\s+nível|cada\s+nível|efeito\w*|melhora\w*|requisito\w*|расширени\w*|предварительн\w*|предпосылк\w*|за\s+уровень|каждый\s+уровень|эффект\w*|бонус\w*|увеличива\w*|уменьша\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ChassisBonusPattern = new(
        @"\b(?:chassis|robot|robot's|robots+bonus|chassiss+bonus|robotcomponent|компонент\w*\s+робот\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PrerequisitePattern = new(
        @"\b(?:prerequisite|prerequisites|requires|required\s+before|unlock|need\s+before|voraussetzung\w*|pré-requisito\w*|requisito\w*|предварительн\w*|предпосылк\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EffectPattern = new(
        @"\b(?:effect|bonus|per\s+level|each\s+level|improves?|affects?|increases?|reduces?|effect\w*|pro\s+stufe|por\s+nível|за\s+уровень|эффект\w*|бонус\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ComparePattern = new(
        @"\b(?:compare|comparison|better|stronger|which\s+one|vs\.?|versus|vergleichen|besser|comparar|melhor|сравни|лучше|сильнее)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FieldSearchPattern = new(
        @"\b(?:which|what)\s+extensions?\b|\bwhich\s+extension\b|\bwelche\s+erweiterung\w*\b|\bqual\s+extensão\b|\bкакое\s+расширение\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SparkyQuestionInterpretation Correct(
        string question,
        SparkyQuestionInterpretation interpretation,
        SparkyKnowledgeBundle bundle)
    {
        // The interpreter has already applied the code-owned scope policy. A catalog
        // cue must never turn an explicit real-world/sensitive-topic refusal back into
        // a game answer.
        if (interpretation.Scope == SparkyConversationScope.OutOfScope)
            return interpretation;

        string text = string.Join(' ', question, interpretation.EnglishSearchQuery);
        bool chassisQuestion = ChassisBonusPattern.IsMatch(text);
        if (chassisQuestion)
            return interpretation;
        bool hasExplicitExtensionCue = ExtensionCuePattern.IsMatch(text) || ComparePattern.IsMatch(text);
        IReadOnlyList<SparkyExtensionRecord> mentioned = SparkyExtensionLookup.FindMentionedExtensions(
            question, interpretation.EnglishSearchQuery, bundle, interpretation.LanguageId);
        bool fieldSearch = FieldSearchPattern.IsMatch(text) && EffectPattern.IsMatch(text);
        bool namedExtensionQuestion = mentioned.Count > 0 && !chassisQuestion &&
                                      (hasExplicitExtensionCue || interpretation.Intent == SparkyIntent.StructuredExtension ||
                                       interpretation.Comparison is { IsComparison: true });
        if (!namedExtensionQuestion && !fieldSearch && interpretation.Intent != SparkyIntent.StructuredExtension)
            return interpretation;

        SparkyExtensionQuestionFocus focus = DetermineFocus(
            text,
            interpretation.ExtensionFocus,
            interpretation.Comparison is { IsComparison: true });
        return interpretation with
        {
            Intent = SparkyIntent.StructuredExtension,
            Scope = SparkyConversationScope.Game,
            ExtensionFocus = focus,
            RobotFocus = null,
            NpcFocus = null,
            ItemFocus = null,
            CatalogFocus = null,
            RequestedAnswerType = focus switch
            {
                SparkyExtensionQuestionFocus.Effect => "ExtensionEffect",
                SparkyExtensionQuestionFocus.Prerequisites => "ExtensionPrerequisites",
                SparkyExtensionQuestionFocus.Compare => interpretation.RequestedAnswerType,
                _ => "ExtensionDetails"
            },
            RouteDecision = interpretation.Intent == SparkyIntent.StructuredExtension
                ? interpretation.RouteDecision
                : new SparkyRouteDecisionDiagnostics("extension_resolver", "extension_question_cue")
        };
    }

    private static SparkyExtensionQuestionFocus DetermineFocus(
        string text,
        SparkyExtensionQuestionFocus? proposed,
        bool hasComparisonIntent)
    {
        if (ComparePattern.IsMatch(text) && hasComparisonIntent)
            return SparkyExtensionQuestionFocus.Compare;
        if (PrerequisitePattern.IsMatch(text))
            return SparkyExtensionQuestionFocus.Prerequisites;
        if (EffectPattern.IsMatch(text) || FieldSearchPattern.IsMatch(text))
            return SparkyExtensionQuestionFocus.Effect;
        return proposed ?? SparkyExtensionQuestionFocus.Details;
    }
}
