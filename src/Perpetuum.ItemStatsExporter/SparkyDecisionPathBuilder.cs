namespace Perpetuum.ItemStatsExporter;

internal static class SparkyDecisionPathBuilder
{
    public static SparkyDecisionPath Build(SparkyTraceTimeline timeline, bool contentAvailable)
    {
        SparkyTraceEvent[] events = timeline.Events
            .OrderBy(traceEvent => traceEvent.RecordedAtUtc)
            .ThenBy(traceEvent => traceEvent.EventId)
            .ToArray();

        SparkyTraceEvent[] ingressEvents = events.Where(traceEvent =>
            (traceEvent.Stage is "request" or "queue") && traceEvent.Source != "AI").ToArray();
        SparkyTraceEvent? ingress = ingressEvents.LastOrDefault(traceEvent => traceEvent.Outcome is "queued" or "rejected" or "dropped")
            ?? ingressEvents.FirstOrDefault();
        SparkyTraceEvent? interpretation = events.LastOrDefault(traceEvent => traceEvent.Stage == "interpretation");
        SparkyTraceEvent? retrieval = events.LastOrDefault(traceEvent => traceEvent.Stage == "retrieval");
        SparkyTraceEvent? answer = events.LastOrDefault(traceEvent => traceEvent.Stage == "answer");
        SparkyTraceEvent[] deliveries = events.Where(traceEvent => traceEvent.Stage == "delivery").ToArray();

        var nodes = new List<SparkyDecisionPathNode>(5)
        {
            ingress is null
                ? new("ingress", "not_observed", "ingress_not_observed", "request_not_observed")
                : BuildIngressNode(ingress),
            BuildInterpretationNode(interpretation, retrieval, answer, contentAvailable),
            BuildRetrievalNode(retrieval, contentAvailable),
            BuildAnswerNode(answer),
            BuildDeliveryNode(deliveries)
        };

        return new SparkyDecisionPath(contentAvailable, nodes);
    }

    private static SparkyDecisionPathNode BuildInterpretationNode(
        SparkyTraceEvent? traceEvent,
        SparkyTraceEvent? retrieval,
        SparkyTraceEvent? answer,
        bool contentAvailable)
    {
        if (traceEvent is null)
            return new("interpretation", "not_run", "interpretation_not_observed", "interpretation_not_reached");

        SparkyRouteDecisionDiagnostics? decision = traceEvent.RouteDecision;
        string decisionCode = decision?.ReasonCode switch
        {
            "model_interpretation" => "route_selected_by_model",
            "deterministic_fallback" => "route_selected_by_fallback",
            "literal_alias_match" => "route_selected_by_alias",
            "context_follow_up" => "route_selected_by_context",
            "scope_policy_override" => "route_changed_by_scope_policy",
            "excluded_alias_phrase" => "route_alias_excluded",
            _ => "route_decision_unavailable"
        };
        string summaryCode = decision?.DecisionSource switch
        {
            "model" => "model_interpreted_request",
            "fallback" => "fallback_interpreted_request",
            "route_alias" => "configured_alias_overrode_route",
            "context_follow_up" => "context_resolved_follow_up",
            "scope_policy" => "scope_policy_adjusted_route",
            _ => "route_decision_not_recorded"
        };

        IReadOnlyList<SparkyResolverEntityReference>? references = contentAvailable &&
            decision?.MatchedAliasPhrase is { Length: > 0 } phrase
                ? [new SparkyResolverEntityReference("configured route alias", phrase)]
                : null;
        string? effectiveIntent = answer?.EffectiveIntent ?? retrieval?.EffectiveIntent ?? traceEvent.EffectiveIntent;
        string? effectiveFocus = answer?.EffectiveFocus ?? retrieval?.EffectiveFocus ?? traceEvent.EffectiveFocus;
        return new SparkyDecisionPathNode(
            "interpretation",
            NormalizeStatus(traceEvent.Outcome),
            decisionCode,
            summaryCode,
            References: references,
            ParsedIntent: traceEvent.Intent,
            EffectiveIntent: effectiveIntent ?? traceEvent.Intent,
            Focus: effectiveFocus ?? traceEvent.Focus,
            Candidates: contentAvailable ? (retrieval?.EntityCandidates ?? traceEvent.EntityCandidates)?.Take(8).ToArray() : null);
    }

    private static SparkyDecisionPathNode BuildIngressNode(SparkyTraceEvent traceEvent)
    {
        (string decisionCode, string summaryCode) = traceEvent.Outcome switch
        {
            "queued" => ("request_queued", "request_queued"),
            "rejected" => ("request_rejected", "request_rejected"),
            "dropped" => ("request_dropped", "request_dropped"),
            "accepted" or "recognized" => ("request_received", "request_received"),
            _ => ("request_status_unknown", "request_status_unknown")
        };
        return new("ingress", NormalizeStatus(traceEvent.Outcome), decisionCode, summaryCode);
    }

    private static SparkyDecisionPathNode BuildRetrievalNode(SparkyTraceEvent? traceEvent, bool contentAvailable)
    {
        if (traceEvent is null)
            return new("retrieval", "not_run", "retrieval_not_observed", "retrieval_not_reached");

        SparkyResolverDiagnostics? resolver = traceEvent.ResolverDiagnostics;
        string summaryCode = resolver switch
        {
            { OutcomeCode: "unsupported", CapabilityCode: "npc_item_family_ranking_unsupported" } => "unsupported_npc_item_family_ranking",
            { OutcomeCode: "resolved" } => "resolver_found_requested_data",
            { OutcomeCode: "not_found" } => "resolver_did_not_find_entity",
            { OutcomeCode: "ambiguous" } => "resolver_found_multiple_candidates",
            { OutcomeCode: "missing_evidence" } => "retrieval_found_no_supporting_evidence",
            { OutcomeCode: "unavailable" } => "resolver_unavailable",
            { OutcomeCode: "not_run" } => "resolver_not_needed",
            _ when traceEvent.SelectedSourceIds is { Count: > 0 } => "knowledge_sources_selected",
            _ => "retrieval_completed_without_diagnostics"
        };
        string decisionCode = resolver?.OutcomeCode switch
        {
            "resolved" => "resolver_resolved",
            "not_found" => "resolver_not_found",
            "ambiguous" => "resolver_ambiguous",
            "unsupported" => "resolver_unsupported",
            "missing_evidence" => "resolver_missing_evidence",
            "unavailable" => "resolver_unavailable",
            "not_run" => "resolver_not_run",
            _ => "retrieval_result_unavailable"
        };

        IReadOnlyList<SparkyResolverEntityReference>? references = contentAvailable ? resolver?.References : null;
        return new SparkyDecisionPathNode(
            "retrieval",
            NormalizeStatus(traceEvent.Outcome),
            decisionCode,
            summaryCode,
            (traceEvent.SelectedSourceIds ?? []).Distinct(StringComparer.Ordinal).Take(32).ToArray(),
            references,
            Query: contentAvailable ? traceEvent.SearchQuery : null,
            ResolverOperation: resolver?.Operation,
            ResolverOutcome: resolver?.OutcomeCode);
    }

    private static SparkyDecisionPathNode BuildAnswerNode(SparkyTraceEvent? traceEvent)
    {
        if (traceEvent is null)
            return new("answer", "not_run", "answer_not_reached", "answer_generation_not_reached");

        bool success = traceEvent.Outcome is "answered" or "completed";
        return new(
            "answer",
            success ? "completed" : NormalizeStatus(traceEvent.Outcome),
            success ? "answer_generated" : "answer_generation_failed",
            success ? "answer_generation_completed" : "answer_generation_failed_before_delivery");
    }

    private static SparkyDecisionPathNode BuildDeliveryNode(IReadOnlyList<SparkyTraceEvent> deliveries)
    {
        if (deliveries.Count == 0)
            return new("delivery", "not_observed", "delivery_not_observed", "delivery_stage_not_recorded");

        SparkyTraceEvent latest = deliveries[^1];
        bool sent = latest.Outcome is "sent" or "completed" or "delivered";
        return new(
            "delivery",
            sent ? "completed" : NormalizeStatus(latest.Outcome),
            sent ? "delivery_succeeded" : "delivery_failed",
            sent ? "response_delivered_to_source" : "response_delivery_failed");
    }

    private static string NormalizeStatus(string value) => value switch
    {
        "recognized" or "rejected" or "queued" or "dropped" or "accepted" or "unauthorized" or "invalid_request" or "busy" or
        "answered" or "not_found" or "unsupported" or "cancelled" or "timeout" or "unavailable" or "returned" or "sent" or
        "failed" or "completed" or "trace_gap" => value,
        _ => "unknown"
    };
}
