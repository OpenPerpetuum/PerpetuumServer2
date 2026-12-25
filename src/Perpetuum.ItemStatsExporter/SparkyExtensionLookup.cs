using System.Text.RegularExpressions;
using System.Globalization;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyExtensionLookup
{
    private const int MaximumPrerequisiteDepth = 8;
    private const int MaximumPrerequisites = 32;
    private static readonly Regex WordPattern = new("[\\p{L}\\p{N}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FollowUpPattern = new(
        @"\b(?:it|its|they|them|their|that|this|those|these|one|same|what\s+about)\b|\b(?:diese|dieser|dieses|ihre|seine|dazu|dafür|essa|esse|isso|dela|dele|этот|эта|это|его|её|них|этого|этой)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FullChainPattern = new(
        @"\b(?:full|all|complete|entire|chain|every\s+prerequisite)\b|(?:vollständig|gesamte|alle\s+voraussetzungen)|(?:cadeia\s+completa|todos\s+os\s+pré-requisitos)|(?:полную\s+цепочк|все\s+предварительн)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SparkyExtensionLookupResult Resolve(
        string question,
        string? englishSearchQuery,
        SparkyKnowledgeBundle bundle,
        int languageId,
        string? contextEntity,
        SparkyExtensionQuestionFocus focus)
    {
        if (!Enum.IsDefined(focus) || bundle.Extensions is null ||
            !bundle.Languages.Any(language => language.LanguageId == languageId))
        {
            return NotFound();
        }

        bool isContextFollowUp = FollowUpPattern.IsMatch(string.Join(' ', question, englishSearchQuery));
        IReadOnlyList<SparkyExtensionRecord> matches = FindMentionedExtensions(question, null, bundle, languageId);
        if (matches.Count == 0 && !isContextFollowUp)
            matches = FindMentionedExtensions(question, englishSearchQuery, bundle, languageId);
        if (matches.Count == 0 && focus == SparkyExtensionQuestionFocus.Effect)
        {
            matches = FindByEffectField(question, englishSearchQuery, bundle, languageId);
        }

        if (matches.Count == 0 && isContextFollowUp && TryResolveContextExtension(contextEntity, bundle, languageId, out SparkyExtensionRecord? contextExtension))
        {
            matches = [contextExtension!];
        }

        if (matches.Count == 1 && FindCrossDomainAmbiguity(question, englishSearchQuery, matches[0], bundle, languageId) is { Count: > 1 } crossDomainCandidates)
            return new SparkyExtensionLookupResult("ambiguous", null, crossDomainCandidates);
        if (matches.Count > 1)
            return Ambiguous(matches, languageId);
        if (matches.Count != 1)
            return NotFound();

        SparkyExtensionRecord selected = matches[0];
        if (!selected.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? view) ||
            string.IsNullOrWhiteSpace(view.DisplayName))
        {
            string? englishName = selected.LocalizedViews.TryGetValue(0, out SparkyLocalizedExtensionView? englishView)
                ? englishView.DisplayName
                : null;
            return new SparkyExtensionLookupResult("untranslated", null,
                string.IsNullOrWhiteSpace(englishName) ? [] : [englishName]);
        }

        SparkyExtensionEffectView? effectView = focus is SparkyExtensionQuestionFocus.Details or SparkyExtensionQuestionFocus.Effect
            ? view.Effect
            : null;
        if (focus == SparkyExtensionQuestionFocus.Effect && effectView is null && string.IsNullOrWhiteSpace(view.Description))
            return new SparkyExtensionLookupResult("effect_unavailable", null, []);
        SparkyExtensionEffectFact? effect = effectView is null
            ? null
            : new SparkyExtensionEffectFact(
                effectView.FieldLabel,
                FormatNumber(effectView.PerLevelContribution, effectView.Digits),
                effectView.Unit,
                effectView.Formula switch
                {
                    "Add" => "additive change",
                    "Modifier" => "multiplicative change",
                    "Inverse" => "inverse multiplier change",
                    _ => "verified change"
                },
                effectView.Formula == "Inverse"
                    ? "This is the normalized level-one change from the neutral baseline; higher levels use the accumulated bonus and may not scale linearly."
                    : null);

        (IReadOnlyList<SparkyExtensionPrerequisiteFact> prerequisites, bool prerequisitesIncomplete) = focus == SparkyExtensionQuestionFocus.Prerequisites
            ? ResolvePrerequisites(selected, bundle, languageId, FullChainPattern.IsMatch(string.Join(' ', question, englishSearchQuery)))
            : ([], false);
        var facts = new SparkyExtensionAnswerFacts(
            view.DisplayName,
            focus,
            selected.Rank,
            focus is SparkyExtensionQuestionFocus.Details or SparkyExtensionQuestionFocus.Effect ? view.Description : null,
            effect,
            prerequisites,
            prerequisitesIncomplete);
        return new SparkyExtensionLookupResult("found", facts, []);
    }

    public static IReadOnlyList<SparkyExtensionRecord> FindMentionedExtensions(
        string? question,
        string? englishSearchQuery,
        SparkyKnowledgeBundle bundle,
        int languageId)
    {
        if (bundle.Extensions is null)
            return [];

        string[] queries = new[] { question, englishSearchQuery }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Normalize(value!))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (queries.Length == 0)
            return [];

        return bundle.Extensions
            .Where(extension => GetNames(extension, languageId)
                .Select(Normalize)
                .Where(alias => alias.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Any(alias => queries.Any(query => PhraseOccurs(query, alias))))
            .ToArray();
    }

    private static IReadOnlyList<SparkyExtensionRecord> FindByEffectField(
        string question,
        string? englishSearchQuery,
        SparkyKnowledgeBundle bundle,
        int languageId)
    {
        string[] queries = new[] { question, englishSearchQuery }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Normalize(value!))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (queries.Length == 0)
            return [];

        return (bundle.Extensions ?? [])
            .Where(extension => extension.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? localized) &&
                                localized.Effect is { } effect &&
                                queries.Any(query =>
                                    PhraseOccurs(query, Normalize(effect.FieldLabel)) ||
                                    PhraseOccurs(Normalize(effect.FieldLabel), query)))
            .ToArray();
    }

    private static bool TryResolveContextExtension(
        string? contextEntity,
        SparkyKnowledgeBundle bundle,
        int languageId,
        out SparkyExtensionRecord? record)
    {
        record = null;
        string normalizedContext = Normalize(contextEntity ?? string.Empty);
        if (normalizedContext.Length == 0)
            return false;

        SparkyExtensionRecord[] matches = (bundle.Extensions ?? [])
            .Where(extension => GetNames(extension, languageId).Any(name => Normalize(name) == normalizedContext))
            .ToArray();
        if (matches.Length != 1)
            return false;

        string[] aliases = GetNames(matches[0], languageId).Select(Normalize).ToArray();
        if (bundle.SearchIndex.AmbiguousAliases.Any(entry =>
                (entry.LanguageId == languageId || entry.LanguageId == 0) &&
                entry.Definitions.Count > 1 &&
                entry.Definitions.Contains(matches[0].DefinitionName, StringComparer.OrdinalIgnoreCase) &&
                aliases.Contains(entry.Alias, StringComparer.Ordinal)))
        {
            return false;
        }

        record = matches[0];
        return true;
    }

    private static (IReadOnlyList<SparkyExtensionPrerequisiteFact> Facts, bool Incomplete) ResolvePrerequisites(
        SparkyExtensionRecord root,
        SparkyKnowledgeBundle bundle,
        int languageId,
        bool includeChain)
    {
        var extensions = (bundle.Extensions ?? []).ToDictionary(extension => extension.ExtensionId);
        var found = new Dictionary<int, SparkyExtensionPrerequisiteFact>();
        var activePath = new HashSet<int> { root.ExtensionId };
        bool incomplete = false;
        Visit(root, 0);
        IReadOnlyList<SparkyExtensionPrerequisiteFact> facts = found.Values
            .OrderBy(fact => fact.ExtensionName, StringComparer.OrdinalIgnoreCase)
            .Take(MaximumPrerequisites)
            .ToArray();
        return (facts, incomplete);

        void Visit(SparkyExtensionRecord extension, int depth)
        {
            if (found.Count >= MaximumPrerequisites)
            {
                incomplete = true;
                return;
            }
            if (depth >= MaximumPrerequisiteDepth)
            {
                incomplete |= extension.Prerequisites.Count > 0;
                return;
            }

            for (int index = 0; index < extension.Prerequisites.Count; index++)
            {
                SparkyExtensionPrerequisite prerequisite = extension.Prerequisites[index];
                if (!extensions.TryGetValue(prerequisite.ExtensionId, out SparkyExtensionRecord? required))
                {
                    incomplete = true;
                    continue;
                }

                if (!required.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? localized) ||
                    string.IsNullOrWhiteSpace(localized.DisplayName))
                {
                    incomplete = true;
                    continue;
                }

                if (!activePath.Add(required.ExtensionId))
                {
                    incomplete = true;
                    continue;
                }

                if (!found.TryGetValue(required.ExtensionId, out SparkyExtensionPrerequisiteFact? existing) ||
                    prerequisite.RequiredLevel > existing.RequiredLevel)
                {
                    found[required.ExtensionId] = new SparkyExtensionPrerequisiteFact(
                        localized.DisplayName,
                        prerequisite.RequiredLevel);
                }

                if (includeChain)
                    Visit(required, depth + 1);
                activePath.Remove(required.ExtensionId);
                if (found.Count >= MaximumPrerequisites && index < extension.Prerequisites.Count - 1)
                {
                    incomplete = true;
                    return;
                }
            }
        }
    }

    private static string[] GetNames(SparkyExtensionRecord extension, int languageId)
    {
        var names = new List<string>();
        if (extension.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? localized) &&
            !string.IsNullOrWhiteSpace(localized.DisplayName))
        {
            names.Add(localized.DisplayName);
        }
        if (extension.LocalizedViews.TryGetValue(0, out SparkyLocalizedExtensionView? english) &&
            !string.IsNullOrWhiteSpace(english.DisplayName) &&
            !names.Contains(english.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            names.Add(english.DisplayName);
        }
        return names.ToArray();
    }

    private static SparkyExtensionLookupResult Ambiguous(IEnumerable<SparkyExtensionRecord> records, int languageId)
    {
        string[] candidates = records
            .Select(record => record.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? view)
                ? view.DisplayName
                : null)
            .OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToArray();
        return new SparkyExtensionLookupResult("ambiguous", null, candidates);
    }

    private static IReadOnlyList<string>? FindCrossDomainAmbiguity(
        string question,
        string? englishSearchQuery,
        SparkyExtensionRecord extension,
        SparkyKnowledgeBundle bundle,
        int languageId)
    {
        string[] queryAliases = new[] { question, englishSearchQuery }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Normalize(value!))
            .Where(value => value.Length > 0)
            .ToArray();
        string[] extensionAliases = GetNames(extension, languageId).Select(Normalize).Where(value => value.Length > 0).ToArray();
        SparkyAliasAmbiguity? ambiguity = bundle.SearchIndex.AmbiguousAliases
            .Where(entry => entry.LanguageId == languageId || entry.LanguageId == 0)
            .Where(entry => entry.Definitions.Contains(extension.DefinitionName, StringComparer.OrdinalIgnoreCase))
            .Where(entry => extensionAliases.Contains(entry.Alias, StringComparer.Ordinal) ||
                            queryAliases.Any(query => PhraseOccurs(query, entry.Alias)))
            .OrderByDescending(entry => entry.Alias.Length)
            .FirstOrDefault();
        if (ambiguity is null)
            return null;

        return ambiguity.Definitions
            .Select(definition => GetPublicName(definition, bundle, languageId))
            .OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToArray();
    }

    private static string? GetPublicName(string definitionName, SparkyKnowledgeBundle bundle, int languageId)
    {
        foreach (WeaponItem item in bundle.Items.Where(item => string.Equals(item.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase)))
        {
            if (item.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedItemView? view) && view.HasLocalizedDisplayName &&
                !string.IsNullOrWhiteSpace(view.DisplayName))
                return view.DisplayName;
            return item.DisplayName;
        }
        foreach (ProductionRecipe recipe in bundle.ProductionRecipes.Where(recipe => string.Equals(recipe.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase)))
        {
            if (recipe.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedRecipeView? view) && !string.IsNullOrWhiteSpace(view.DisplayName))
                return view.DisplayName;
            return recipe.DisplayName;
        }
        SparkyRobotRecord? robot = bundle.Robots.FirstOrDefault(record => string.Equals(record.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase));
        if (robot is not null && robot.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedRobotView? robotView))
            return robotView.DisplayName;
        SparkyRobotModuleRecord? module = bundle.RobotModules.FirstOrDefault(record => string.Equals(record.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase));
        if (module is not null && module.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedRobotModuleView? moduleView))
            return moduleView.DisplayName;
        SparkyNpcRecord? npc = bundle.Npcs.FirstOrDefault(record => string.Equals(record.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase));
        if (npc is not null && npc.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? npcView))
            return npcView.DisplayName;
        SparkyExtensionRecord? extension = bundle.Extensions?.FirstOrDefault(record => string.Equals(record.DefinitionName, definitionName, StringComparison.OrdinalIgnoreCase));
        return extension is not null && extension.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedExtensionView? extensionView)
            ? extensionView.DisplayName
            : null;
    }

    private static bool PhraseOccurs(string normalizedText, string normalizedPhrase) =>
        normalizedPhrase.Length > 0 && $" {normalizedText} ".Contains($" {normalizedPhrase} ", StringComparison.Ordinal);

    private static string Normalize(string value) => string.Join(' ', WordPattern.Matches(value.ToLowerInvariant())
        .Select(match => match.Value));

    private static string FormatNumber(double value, int digits)
    {
        int decimals = Math.Clamp(digits, 0, 15);
        string format = decimals == 0 ? "0" : $"0.{new string('#', decimals)}";
        return value.ToString(format, CultureInfo.InvariantCulture);
    }

    private static SparkyExtensionLookupResult NotFound() => new("not_found", null, []);
}
