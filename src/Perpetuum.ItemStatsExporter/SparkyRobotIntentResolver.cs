using System.Text.RegularExpressions;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyRobotIntentResolver
{
    private static readonly Regex StatsPattern = new(
        @"\b(?:stats?|statistics|attributes?|properties|values?|werte|eigenschaften|attribute|statistiken|estat[ií]sticas|atributos|propriedades|valores|характеристик\w*|статистик\w*|параметр\w*|свойств\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BonusPattern = new(
        @"\b(?:bonuses|bonus|boni|b[oô]nus|bónus|бонус\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ComponentPattern = new(
        @"\b(?:components?|parts?|head|chassis|legs?|slots?|slot\s+count|komponenten?|bestandteile?|bauteile?|teile|kopf|bein(?:e)?|slots?|componentes?|partes|peças|pecas|cabeça|cabeca|chassi|perna(?:s)?|ranhuras?|компонент\w*|част\w*|голов\w*|шасс\w*|ног\w*|слот\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SlotCountPattern = new(
        @"\b(?:how\s+many\s+(?:leg|head|chassis)?\s*slots?|number\s+of\s+(?:leg|head|chassis)?\s*slots?|slots?\s+(?:on|in|does|do)|slot\s+count|anzahl\s+(?:der\s+)?(?:bein|kopf|chassis)?\s*slots?|quantos?\s+(?:slots?|ranhuras?)|сколько\s+(?:слот\w*|ячеек))\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SpecificComponentPattern = new(
        @"\b(leg|legs|head|chassis|bein|beine|kopf|perna|pernas|cabeça|cabeca|chassi|ног\w*|голов\w*|шасс\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CompatibilityPattern = new(
        @"\b(?:fit|fits|fitting|compatible|compatibility|equip|equipped|install|installed|passen|passt|passend|kompatibel|einbauen|cabe|encaix\w*|serve|compat[ií]vel|equip\w*|instal\w*|подойд\w*|совместим\w*|установ\w*|помест\w*|встав\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RobotTermPattern = new(
        @"\b(?:robots?|robot models?|roboter|rob[oô]s?|робот\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FastestPattern = new(
        @"\b(?:fastest|quickest|top\s+speed|highest\s+(?:top\s+)?speed|maximum\s+speed|most\s+speed|schnellst\w*|h[oö]chst\w*\s+geschwindigkeit|mais\s+r[aá]pid\w*|maior\s+velocidade|сам\w*\s+быстр\w*|наибольш\w*\s+скорост\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ComparePattern = new(
        @"\b(?:compare|comparison|compared|difference\w*|versus|vs\.?|vergleich\w*|unterschied\w*|compar\w*|diferen[çc]\w*|сравн\w*|разниц\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LaserTermPattern = new(
        @"\b(?:lasers?|laserwaffen|laserwaffe|l[aá]ser\w*|лазер\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LaserCatalogPattern = new(
        @"\b(?:list|all|which|know|catalog(?:ue)?|liste|alle|welche|kennen|lista|todos|todas|quais|conhece|перечисл\w*|все|какие|знаешь)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LaserCatalogSubjectPattern = new(
        @"\b(?:lasers|laser\s+(?:modules|weapons)|laserwaffen|l[aá]seres|(?:welche|alle)\s+laser|(?:m[oó]dulos?|armas?)\s+(?:de|do|da)\s+l[aá]ser\w*|лазеры|лазер\w*\s+модул\w*|модул\w*\s+лазер\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RecipePattern = new(
        @"\b(?:recipes?|production|materials?|ingredients?|manufacturing|rezept\w*|herstell\w*|materialien|receita\w*|materiais|рецепт\w*|материал\w*|ингредиент\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SparkyQuestionInterpretation CorrectStructuredItemQuestion(
        string question,
        SparkyQuestionInterpretation interpretation,
        SparkyKnowledgeBundle bundle,
        IReadOnlyList<SparkyKnowledgeOverlay>? knowledgeOverlays = null)
    {
        if (interpretation.Comparison is { IsComparison: true })
        {
            // A conversational comparison is routed by SparkyComparisonSubjectResolver.
            // Never reinterpret its omitted-subject follow-up as a global Fastest query.
            return interpretation.Intent == SparkyIntent.StructuredRobot
                ? interpretation with { RobotFocus = SparkyRobotQuestionFocus.CompareStats }
                : interpretation;
        }

        string searchText = string.Join(' ', new[] { question, interpretation.EnglishSearchQuery }
            .Where(value => !string.IsNullOrWhiteSpace(value)));

        if (LaserTermPattern.IsMatch(searchText) && LaserCatalogPattern.IsMatch(searchText) &&
            LaserCatalogSubjectPattern.IsMatch(searchText))
        {
            return interpretation with
            {
                Intent = SparkyIntent.StructuredModuleCatalog,
                RobotFocus = null,
                CatalogFocus = SparkyModuleCatalogFocus.Lasers
            };
        }

        if (ComparePattern.IsMatch(searchText))
        {
            IReadOnlyList<SparkyRobotRecord> mentionedRobots = SparkyRobotLookup.FindMentionedRobots(
                question,
                interpretation.EnglishSearchQuery,
                bundle,
                interpretation.LanguageId,
                knowledgeOverlays);
            if (mentionedRobots.Count >= 2)
            {
                if (BonusPattern.IsMatch(searchText) ||
                    ComponentPattern.IsMatch(searchText) ||
                    CompatibilityPattern.IsMatch(searchText) ||
                    RecipePattern.IsMatch(searchText))
                {
                    return interpretation;
                }

                return interpretation with
                {
                    Intent = SparkyIntent.StructuredRobot,
                    RobotFocus = SparkyRobotQuestionFocus.CompareStats,
                    CatalogFocus = null
                };
            }
        }

        if (RobotTermPattern.IsMatch(searchText) && FastestPattern.IsMatch(searchText))
        {
            IReadOnlyList<SparkyRobotRecord> mentionedRobots = SparkyRobotLookup.FindMentionedRobots(
                question,
                interpretation.EnglishSearchQuery,
                bundle,
                interpretation.LanguageId,
                knowledgeOverlays);
            SparkyRobotQuestionFocus speedFocus = mentionedRobots.Count switch
            {
                0 => SparkyRobotQuestionFocus.Fastest,
                1 => SparkyRobotQuestionFocus.Stats,
                _ => SparkyRobotQuestionFocus.CompareStats
            };
            return interpretation with
            {
                Intent = SparkyIntent.StructuredRobot,
                RobotFocus = speedFocus,
                CatalogFocus = null
            };
        }

        if (interpretation.Intent != SparkyIntent.StructuredItem ||
            !SparkyRobotLookup.ContainsRobotMention(
                question,
                interpretation.EnglishSearchQuery,
                bundle,
                interpretation.LanguageId,
                knowledgeOverlays))
        {
            return interpretation;
        }

        bool hasStats = StatsPattern.IsMatch(searchText);
        bool hasBonuses = BonusPattern.IsMatch(searchText);
        bool hasComponents = ComponentPattern.IsMatch(searchText);
        bool asksSlotCount = SlotCountPattern.IsMatch(searchText);

        SparkyRobotQuestionFocus? focus = null;
        if (asksSlotCount)
        {
            focus = SparkyRobotQuestionFocus.Components;
        }
        else if (CompatibilityPattern.IsMatch(searchText))
        {
            focus = SparkyRobotQuestionFocus.ModuleCompatibility;
        }
        else if (hasBonuses && hasStats || hasStats && hasComponents)
        {
            focus = SparkyRobotQuestionFocus.General;
        }
        else if (hasBonuses)
        {
            focus = SparkyRobotQuestionFocus.ChassisBonus;
        }
        else if (hasComponents)
        {
            focus = SparkyRobotQuestionFocus.Components;
        }
        else if (hasStats)
        {
            focus = SparkyRobotQuestionFocus.Stats;
        }

        return focus is null
            ? interpretation
            : interpretation with
            {
                Intent = SparkyIntent.StructuredRobot,
                RobotFocus = focus,
                CatalogFocus = null
            };
    }

    public static string? GetRequestedComponentType(string question, string? englishSearchQuery)
    {
        string searchText = string.Join(' ', new[] { question, englishSearchQuery }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (!SlotCountPattern.IsMatch(searchText))
        {
            return null;
        }

        Match match = SpecificComponentPattern.Match(searchText);
        if (!match.Success)
        {
            return null;
        }

        string value = match.Value.ToLowerInvariant();
        if (value.StartsWith("leg", StringComparison.Ordinal) || value.StartsWith("bein", StringComparison.Ordinal) ||
            value.StartsWith("perna", StringComparison.Ordinal) || value.StartsWith("ног", StringComparison.Ordinal))
        {
            return "Leg";
        }

        if (value.StartsWith("head", StringComparison.Ordinal) || value.StartsWith("kopf", StringComparison.Ordinal) ||
            value.StartsWith("cabe", StringComparison.Ordinal) || value.StartsWith("голов", StringComparison.Ordinal))
        {
            return "Head";
        }

        if (value.StartsWith("chassis", StringComparison.Ordinal) || value.StartsWith("chassi", StringComparison.Ordinal) ||
            value.StartsWith("шасс", StringComparison.Ordinal))
        {
            return "Chassis";
        }

        return null;
    }
}
