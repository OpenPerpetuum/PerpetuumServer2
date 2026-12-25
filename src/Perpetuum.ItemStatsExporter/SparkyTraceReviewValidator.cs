using System.Globalization;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyTraceReviewValidator
{
    private const string CandidateOverlayId = "trace-review-candidate";
    private const string CandidateOverlayProvenance = "Trace review candidate";

    public static bool TryValidatePatch(
        SparkyReviewPatch patch,
        SparkyProfileSnapshot target,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(patch);
        ArgumentNullException.ThrowIfNull(target);

        var validationErrors = new List<string>();
        if (target.Profile != SparkyApiProfile.Dev)
        {
            validationErrors.Add("Trace-review patches can target only the Dev profile.");
            errors = validationErrors;
            return false;
        }

        SparkyProfileDraft configuration = target.Configuration;
        SparkyProfileDraft candidate = patch switch
        {
            SparkyRouteAliasPatch route when route.Alias is not null =>
                configuration with { RouteAliases = (configuration.RouteAliases ?? []).Append(route.Alias).ToArray() },
            SparkyEntityAliasPatch entity => configuration with
            {
                KnowledgeOverlays = (configuration.KnowledgeOverlays ?? []).Append(CreateOverlay(entity)).ToArray()
            },
            SparkyRetrievalSettingsPatch retrieval when retrieval.Settings is not null =>
                configuration with { Retrieval = retrieval.Settings },
            SparkyAnswerGenerationSettingsPatch answer => configuration with
            {
                AnswerTemperature = answer.Temperature ?? configuration.AnswerTemperature,
                AnswerTopP = answer.TopP ?? configuration.AnswerTopP
            },
            _ => configuration
        };

        IReadOnlySet<int> supportedLanguageIds = target.Bundle.Languages
            .Select(language => language.LanguageId)
            .ToHashSet();
        validationErrors.AddRange(SparkyProfileValidator.Validate(
            candidate,
            supportedLanguageIds,
            Math.Max(1, configuration.MaxConcurrentRequests)));
        validationErrors.AddRange(SparkyKnowledgeOverlayValidator.Validate(
            target.Bundle,
            supportedLanguageIds,
            candidate.KnowledgeOverlays));

        if (patch is SparkyEntityAliasPatch entityPatch)
        {
            ValidateEntityAlias(entityPatch, target.Bundle, configuration.KnowledgeOverlays ?? [], validationErrors);
        }

        errors = validationErrors.Distinct(StringComparer.Ordinal).ToArray();
        return errors.Count == 0;
    }

    public static bool TryApplyPatch(
        SparkyReviewPatch patch,
        SparkyProfileSnapshot target,
        out SparkyProfileDraft? candidate,
        out IReadOnlyList<string> errors)
    {
        if (!TryValidatePatch(patch, target, out errors))
        {
            candidate = null;
            return false;
        }

        SparkyProfileDraft configuration = target.Configuration;
        candidate = patch switch
        {
            SparkyRouteAliasPatch route => configuration with
            {
                RouteAliases = (configuration.RouteAliases ?? []).Append(route.Alias).ToArray()
            },
            SparkyEntityAliasPatch entity => configuration with
            {
                KnowledgeOverlays = (configuration.KnowledgeOverlays ?? []).Append(CreateOverlay(entity)).ToArray()
            },
            SparkyRetrievalSettingsPatch retrieval => configuration with { Retrieval = retrieval.Settings },
            SparkyAnswerGenerationSettingsPatch answer => configuration with
            {
                AnswerTemperature = answer.Temperature ?? configuration.AnswerTemperature,
                AnswerTopP = answer.TopP ?? configuration.AnswerTopP
            },
            _ => null
        };

        if (candidate is null)
        {
            errors = ["The proposed patch type is not supported."];
            return false;
        }

        return true;
    }

    private static void ValidateEntityAlias(
        SparkyEntityAliasPatch patch,
        SparkyKnowledgeBundle bundle,
        IReadOnlyList<SparkyKnowledgeOverlay> existingOverlays,
        List<string> errors)
    {
        if (patch.EntityKind is not ("item" or "robot" or "robotModule" or "npc"))
        {
            errors.Add("Entity alias kind must be item, robot, robotModule, or npc.");
            return;
        }

        string kind = patch.EntityKind;
        string canonical = patch.CanonicalDefinitionName ?? string.Empty;
        if (!HasExactlyOneTarget(bundle, kind, canonical))
        {
            errors.Add("Entity alias canonical target must identify exactly one entity in the active Dev bundle.");
            return;
        }

        if (!SparkyProfileValidator.IsLiteralPhrase(patch.Phrase))
        {
            errors.Add("Entity alias phrase must be a literal phrase of 1–8 words and at most 80 characters.");
            return;
        }

        string normalizedPhrase = SparkyProfileValidator.NormalizePhrase(patch.Phrase);
        if (GetBaseEntityAliases(bundle, kind, patch.LanguageId)
            .Any(alias => SparkyProfileValidator.NormalizePhrase(alias.Phrase) == normalizedPhrase))
        {
            errors.Add("Entity alias phrase already exists in the active Dev bundle for this entity kind and language.");
        }

        if (existingOverlays.Any(overlay => overlay.Kind == "entity_alias" && overlay.EntityKind == kind &&
                overlay.LanguageId == patch.LanguageId && overlay.Phrase is not null &&
                SparkyProfileValidator.NormalizePhrase(overlay.Phrase) == normalizedPhrase))
        {
            errors.Add("Entity alias phrase already exists in the Dev profile overlays for this entity kind and language.");
        }
    }

    private static IEnumerable<(string Phrase, string DefinitionName)> GetBaseEntityAliases(
        SparkyKnowledgeBundle bundle,
        string kind,
        int languageId)
    {
        return kind switch
        {
            "item" => bundle.Items.SelectMany(item =>
            {
                item.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedItemView? view);
                return new[] { (view?.DisplayName, item.DefinitionName), (item.DisplayName, item.DefinitionName) }
                    .Where(alias => !string.IsNullOrWhiteSpace(alias.Item1))
                    .Select(alias => (alias.Item1!, alias.DefinitionName));
            }),
            "robot" => bundle.Robots.Select(robot =>
            {
                robot.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedRobotView? view);
                return (view?.DisplayName, robot.DefinitionName);
            }).Where(alias => !string.IsNullOrWhiteSpace(alias.DisplayName)).Select(alias => (alias.DisplayName!, alias.DefinitionName)),
            "robotModule" => bundle.RobotModules.Select(module =>
            {
                module.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedRobotModuleView? view);
                return (view?.DisplayName, module.DefinitionName);
            }).Where(alias => !string.IsNullOrWhiteSpace(alias.DisplayName)).Select(alias => (alias.DisplayName!, alias.DefinitionName)),
            "npc" => bundle.Npcs.Select(npc =>
            {
                npc.LocalizedViews.TryGetValue(languageId, out SparkyLocalizedNpcView? view);
                return (view?.DisplayName, npc.DefinitionName);
            }).Where(alias => !string.IsNullOrWhiteSpace(alias.DisplayName)).Select(alias => (alias.DisplayName!, alias.DefinitionName)),
            _ => []
        };
    }

    private static bool HasExactlyOneTarget(SparkyKnowledgeBundle bundle, string kind, string definitionName)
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

    private static SparkyKnowledgeOverlay CreateOverlay(SparkyEntityAliasPatch patch) => new(
        "review-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
        "entity_alias",
        patch.LanguageId,
        patch.Phrase,
        patch.EntityKind,
        patch.CanonicalDefinitionName,
        null,
        null,
        CandidateOverlayProvenance);

}
