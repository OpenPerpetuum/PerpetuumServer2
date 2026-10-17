using System.Text.Json.Serialization;

namespace Perpetuum.ItemStatsExporter;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyTraceEventRequest(
    Guid EventId,
    Guid RequestId,
    string Source,
    string Stage,
    string Outcome,
    DateTimeOffset RecordedAtUtc,
    long? ElapsedMilliseconds = null,
    string? DetailCode = null);

internal sealed record SparkySelectedKnowledgeEvidence(
    string SourceId,
    int? LanguageId,
    string Authority,
    string Text);

internal sealed record SparkyRouteDecisionDiagnostics(
    string DecisionSource,
    string ReasonCode,
    string? MatchedAliasPhrase = null);

internal sealed record SparkyResolverEntityReference(
    string CanonicalName,
    string? DisplayName = null);

internal sealed record SparkyResolverDiagnostics(
    string Operation,
    string EntityKind,
    string OutcomeCode,
    string? CapabilityCode = null,
    IReadOnlyList<SparkyResolverEntityReference>? References = null);

internal sealed record SparkyTraceEvent(
    Guid EventId,
    Guid RequestId,
    string Source,
    string Stage,
    string Outcome,
    DateTimeOffset RecordedAtUtc,
    long? ElapsedMilliseconds = null,
    string? DetailCode = null,
    string? Intent = null,
    string? Focus = null,
    string? SearchQuery = null,
    IReadOnlyList<string>? EntityCandidates = null,
    IReadOnlyList<string>? SelectedSourceIds = null,
    string? ModelId = null,
    string? ConfigRevision = null,
    string? BundleVersion = null,
    string? Question = null,
    string? Answer = null,
    string? FinishStatus = null,
    double? AnswerTemperature = null,
    double? AnswerTopP = null,
    int? ConversationHistoryTurns = null,
    int? ConversationHistoryCharacters = null,
    int? ContextMessageCount = null,
    int? ContextCharacterCount = null,
    bool? HasContextSummary = null,
    bool? HasPendingClarification = null,
    bool? ContextBudgetTrimmed = null,
    string? EffectiveIntent = null,
    string? EffectiveFocus = null,
    string? ResolverCategory = null,
    string? ResolverOutcome = null,
    int? ComparisonSubjectCount = null,
    string? ComparisonAttributeCategory = null,
    string? ComparisonResultCategory = null,
    IReadOnlyList<SparkyConversationTurn>? ContextTurns = null,
    string? ContextSummary = null,
    SparkyPendingClarification? PendingClarification = null,
    SparkyComparisonDiagnostics? ComparisonDiagnostics = null,
    string? LiveKnowledgeProvider = null,
    int? LiveKnowledgeSchemaVersion = null,
    string? LiveKnowledgeHash = null,
    double? LiveKnowledgeCaptureAgeMinutes = null,
    string? LiveKnowledgeFreshness = null,
    IReadOnlyList<SparkySelectedKnowledgeEvidence>? SelectedEvidence = null,
    SparkyRouteDecisionDiagnostics? RouteDecision = null,
    SparkyResolverDiagnostics? ResolverDiagnostics = null);

internal sealed record SparkyTraceAppendResult(
    IReadOnlyList<Guid> AcknowledgedEventIds,
    IReadOnlyList<Guid> ConflictingEventIds);

internal sealed record SparkyTraceTimeline(
    Guid RequestId,
    SparkyApiProfile Environment,
    IReadOnlyList<SparkyTraceEvent> Events);

internal sealed record SparkyDecisionPathNode(
    string Stage,
    string Status,
    string DecisionCode,
    string SummaryCode,
    IReadOnlyList<string>? SelectedSourceIds = null,
    IReadOnlyList<SparkyResolverEntityReference>? References = null,
    string? ParsedIntent = null,
    string? EffectiveIntent = null,
    string? Focus = null,
    string? Query = null,
    IReadOnlyList<string>? Candidates = null,
    string? ResolverOperation = null,
    string? ResolverOutcome = null);

internal sealed record SparkyDecisionPath(
    bool ContentAvailable,
    IReadOnlyList<SparkyDecisionPathNode> Nodes);

internal sealed record SparkyTraceQuery(
    SparkyApiProfile Environment,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? Source = null,
    string? Outcome = null,
    int Limit = 50,
    string? Label = null,
    IReadOnlyList<SparkyReviewStatus>? ReviewStatuses = null);

internal sealed record SparkyTraceSummary(
    Guid RequestId,
    SparkyApiProfile Environment,
    DateTimeOffset FirstRecordedAtUtc,
    DateTimeOffset LastRecordedAtUtc,
    string? Source,
    string? Outcome,
    string? Question,
    string? Answer,
    IReadOnlyList<string>? Labels = null,
    SparkyReviewStatus ReviewStatus = SparkyReviewStatus.New);

internal sealed record SparkyTraceFeedback(
    Guid FeedbackId,
    Guid RequestId,
    string Label,
    string? Note,
    DateTimeOffset CreatedAtUtc);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyTraceFeedbackRequest(string Label, string? Note = null);

internal sealed record SparkyEvaluationExample(
    Guid ExampleId,
    Guid RequestId,
    string Question,
    string? ExpectedIntent,
    IReadOnlyList<string> ExpectedProperties,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<SparkyEvaluationTurn>? Turns = null,
    string? Note = null,
    bool IsGolden = false);

internal sealed record SparkyEvaluationTurn(
    string Question,
    string? ExpectedScope = null,
    string? ExpectedIntent = null,
    string? ExpectedEntity = null,
    IReadOnlyList<string>? ExpectedSourceIds = null,
    IReadOnlyList<string>? RequiredFacts = null,
    IReadOnlyList<string>? ForbiddenClaims = null,
    IReadOnlyList<string>? ExpectedProperties = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyEvaluationExampleRequest(
    Guid RequestId,
    string? ExpectedIntent,
    IReadOnlyList<string>? ExpectedProperties,
    IReadOnlyList<SparkyEvaluationTurn>? Turns = null,
    string? Note = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReplayRequest(
    SparkyApiProfile Environment,
    string DraftRevisionId,
    IReadOnlyList<Guid> ExampleIds,
    string? LiveKnowledgeFixtureId = null);

internal sealed record SparkyReplayOutput(
    string Status,
    string? Intent,
    IReadOnlyList<string>? Entities,
    IReadOnlyList<string>? SelectedSourceIds,
    string? Answer,
    string? Scope = null,
    string? SearchQuery = null,
    string? StructuredFactsSummary = null,
    SparkyReplayProfileMetadata? Metadata = null,
    string? EffectiveIntent = null,
    string? EffectiveFocus = null,
    string? ResolverOutcome = null,
    string? ComparisonSummary = null,
    SparkyLiveKnowledgeDiagnostics? LiveKnowledge = null,
    IReadOnlyList<SparkyResolverEntityReference>? ResolverReferences = null);

internal sealed record SparkyReplayProfileMetadata(
    string ModelId,
    string ProfileRevisionId,
    string BundleVersion,
    double AnswerTemperature,
    double AnswerTopP,
    int ConversationHistoryTurns,
    int ConversationHistoryCharacters);

internal sealed record SparkyReplayTurnResult(
    string Question,
    SparkyEvaluationTurn Expected,
    SparkyReplayOutput Active,
    SparkyReplayOutput Candidate,
    SparkyReplayOutput? Baseline = null,
    IReadOnlyList<SparkyReplayAssertion>? Assertions = null);

internal sealed record SparkyReplayComparison(
    Guid ExampleId,
    string Question,
    string? ExpectedIntent,
    IReadOnlyList<string> ExpectedProperties,
    SparkyReplayOutput Active,
    SparkyReplayOutput Candidate,
    IReadOnlyList<SparkyReplayTurnResult>? Turns = null,
    SparkyReplayOutput? Baseline = null,
    IReadOnlyList<SparkyReplayAssertion>? Assertions = null,
    bool IsGolden = false);

internal sealed record SparkyReplayRun(
    Guid ReplayId,
    SparkyApiProfile Environment,
    string ActiveRevisionId,
    string CandidateRevisionId,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<SparkyReplayComparison> Results,
    bool ContentExpired = false);

internal sealed record SparkyTraceRetentionResult(
    int ContentRowsCleared,
    int MetadataRowsDeleted,
    int ReplayContentRowsCleared = 0,
    int EvaluationQuestionsCleared = 0,
    int FeedbackNotesCleared = 0);
