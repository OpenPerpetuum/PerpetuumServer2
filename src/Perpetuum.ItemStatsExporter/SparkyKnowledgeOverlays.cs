using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyKnowledgeOverlay(
    string OverlayId,
    string Kind,
    int LanguageId,
    string? Phrase,
    string? EntityKind,
    string? CanonicalDefinitionName,
    string? SourceCategory,
    string? Text,
    string Provenance);

internal static class SparkyKnowledgeOverlayValidator
{
    public const int MaximumOverlays = 32;
    public const int MaximumPassages = 16;
    public const int MaximumPassageCharacters = 1600;
    public const int MaximumProvenanceCharacters = 300;

    private static readonly Regex OverlayIdPattern = new("\\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}\\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> EntityKinds = new(StringComparer.Ordinal)
    {
        "item", "robot", "robotModule", "npc"
    };
    private static readonly HashSet<string> SourceCategories = new(StringComparer.Ordinal)
    {
        "mechanics", "lore"
    };

    public static IReadOnlyList<string> Validate(
        SparkyKnowledgeBundle bundle,
        IReadOnlySet<int> supportedLanguageIds,
        IReadOnlyList<SparkyKnowledgeOverlay>? overlays)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(supportedLanguageIds);
        if (overlays is null)
            return ["KnowledgeOverlays is required; use an empty list when there are no overlays."];

        var errors = new List<string>();
        if (overlays.Count > MaximumOverlays)
            errors.Add($"KnowledgeOverlays may contain at most {MaximumOverlays} entries.");
        if (overlays.Count(overlay => overlay?.Kind == "curated_passage") > MaximumPassages)
            errors.Add($"KnowledgeOverlays may contain at most {MaximumPassages} curated passages.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var aliasKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SparkyKnowledgeOverlay? overlay in overlays)
        {
            if (overlay is null)
            {
                errors.Add("KnowledgeOverlays cannot contain null entries.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(overlay.OverlayId) || !OverlayIdPattern.IsMatch(overlay.OverlayId) || !ids.Add(overlay.OverlayId))
                errors.Add("OverlayId must be unique and contain 1–64 letters, digits, dots, underscores, or hyphens.");
            if (!supportedLanguageIds.Contains(overlay.LanguageId))
                errors.Add("Knowledge overlay LanguageId is not supported by the selected bundle.");
            if (string.IsNullOrWhiteSpace(overlay.Provenance) || overlay.Provenance.Length > MaximumProvenanceCharacters ||
                overlay.Provenance.Any(char.IsControl))
                errors.Add($"Knowledge overlay Provenance must be plain text of 1–{MaximumProvenanceCharacters} characters.");

            switch (overlay.Kind)
            {
                case "entity_alias":
                    ValidateAlias(bundle, overlay, aliasKeys, errors);
                    break;
                case "curated_passage":
                    ValidatePassage(overlay, errors);
                    break;
                default:
                    errors.Add("Knowledge overlay Kind must be entity_alias or curated_passage.");
                    break;
            }
        }

        return errors.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static void ValidateAlias(
        SparkyKnowledgeBundle bundle,
        SparkyKnowledgeOverlay overlay,
        HashSet<string> aliasKeys,
        List<string> errors)
    {
        if (!SparkyProfileValidator.IsLiteralPhrase(overlay.Phrase))
            errors.Add("Entity alias Phrase must be a literal phrase of 1–8 words and at most 80 characters.");
        else if (overlay.EntityKind is not null && !aliasKeys.Add(
                     $"{overlay.EntityKind}:{overlay.LanguageId.ToString(CultureInfo.InvariantCulture)}:{SparkyProfileValidator.NormalizePhrase(overlay.Phrase!)}"))
            errors.Add("Knowledge overlays cannot contain a duplicate alias phrase for the same entity kind and language.");

        if (overlay.EntityKind is null || !EntityKinds.Contains(overlay.EntityKind))
        {
            errors.Add("Entity alias EntityKind must be item, robot, robotModule, or npc.");
        }
        else if (string.IsNullOrWhiteSpace(overlay.CanonicalDefinitionName) ||
                 !ContainsTarget(bundle, overlay.EntityKind, overlay.CanonicalDefinitionName))
        {
            errors.Add("Entity alias canonical target is missing or does not belong to the selected entity kind in this bundle.");
        }

        if (overlay.SourceCategory is not null || overlay.Text is not null)
            errors.Add("Entity alias contains fields reserved for curated passages.");
    }

    private static void ValidatePassage(SparkyKnowledgeOverlay overlay, List<string> errors)
    {
        if (overlay.Phrase is not null || overlay.EntityKind is not null || overlay.CanonicalDefinitionName is not null)
            errors.Add("Curated passage contains entity alias fields.");
        if (overlay.SourceCategory is null || !SourceCategories.Contains(overlay.SourceCategory))
            errors.Add("Curated passage SourceCategory must be mechanics or lore.");
        if (string.IsNullOrWhiteSpace(overlay.Text) || overlay.Text.Length > MaximumPassageCharacters ||
            overlay.Text.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t'))
            errors.Add($"Curated passage Text must be plain text of 1–{MaximumPassageCharacters} characters without control characters.");
    }

    private static bool ContainsTarget(SparkyKnowledgeBundle bundle, string kind, string definitionName)
    {
        IEnumerable<string> targets = kind switch
        {
            "item" => bundle.Items.Select(item => item.DefinitionName),
            "robot" => bundle.Robots.Select(robot => robot.DefinitionName),
            "robotModule" => bundle.RobotModules.Select(module => module.DefinitionName),
            "npc" => bundle.Npcs.Select(npc => npc.DefinitionName),
            _ => []
        };
        return targets.Count(target => string.Equals(target, definitionName, StringComparison.OrdinalIgnoreCase)) == 1;
    }
}

internal static class SparkyKnowledgeOverlayProjector
{
    public static IReadOnlyList<string> GetAliases(
        IReadOnlyList<SparkyKnowledgeOverlay>? overlays,
        string entityKind,
        string canonicalDefinitionName,
        int? languageId = null) =>
        (overlays ?? [])
        .Where(overlay => overlay.Kind == "entity_alias" && overlay.EntityKind == entityKind &&
                          string.Equals(overlay.CanonicalDefinitionName, canonicalDefinitionName, StringComparison.OrdinalIgnoreCase) &&
                          (languageId is null || overlay.LanguageId == languageId))
        .Select(overlay => overlay.Phrase!)
        .ToArray();

    public static IReadOnlyList<SparkyKnowledgePassage> GetPassages(IReadOnlyList<SparkyKnowledgeOverlay>? overlays)
    {
        return (overlays ?? [])
            .Where(overlay => overlay.Kind == "curated_passage" && !string.IsNullOrWhiteSpace(overlay.Text))
            .Select(overlay => new SparkyKnowledgePassage(
                "panel-overlay-" + overlay.OverlayId,
                overlay.SourceCategory!,
                "profile-overlay",
                Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(overlay.Text!))),
                overlay.Text!,
                overlay.LanguageId,
                "operator-overlay"))
            .ToArray();
    }
}
