using System.Text.Json.Serialization;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyTraceReviewLimits
{
    public const int MaximumTracesPerRun = 200;
}

internal enum SparkyReviewStatus
{
    New,
    InReview,
    Resolved,
    Deferred
}

internal enum SparkyReviewRunStatus
{
    Queued,
    Running,
    Interrupted,
    Completed,
    Cancelled,
    Failed
}

internal enum SparkyReviewCandidateStatus
{
    Proposed,
    NeedsExpectations,
    Validating,
    Validated,
    Regression,
    Blocked,
    Accepted,
    Rejected,
    Deferred,
    Stale
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyTraceReviewFilter(
    SparkyApiProfile Profile,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? Source = null,
    string? Outcome = null,
    IReadOnlyList<string>? FeedbackLabels = null,
    IReadOnlyList<SparkyReviewStatus>? ReviewStatuses = null,
    int MaximumTraceCount = 100);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyTraceReviewStatusRequest(SparkyReviewStatus Status, string? Note = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyGoldenActionRequest(string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyGoldenRevisionRequest(SparkyGoldenExpectation Expectation, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewCandidateExpectationRequest(
    SparkyReviewCandidateExpectations Expectations,
    string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewCandidateExpectations(
    IReadOnlyList<SparkyReviewTraceExpectation> AffectedCases,
    IReadOnlyList<Guid> GoldenExampleIds,
    IReadOnlyDictionary<Guid, bool>? GoldenChecklistPassed = null,
    IReadOnlyDictionary<Guid, string>? GoldenChecklistReasons = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewTraceExpectation(
    Guid TraceRequestId,
    IReadOnlyList<SparkyEvaluationTurn> Turns,
    bool? ChecklistPassed = null,
    string? ChecklistReason = null);

internal sealed record SparkyReviewReplayCase(
    Guid ExampleId,
    IReadOnlyList<SparkyEvaluationTurn> Turns,
    bool IsGolden,
    bool? ChecklistPassed = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewCandidateReplayRequest(string? LiveKnowledgeFixtureId = null);

internal sealed record SparkyReviewCandidateReplaySummary(
    Guid ReplayId,
    SparkyReviewCandidateStatus Status,
    int AffectedCaseCount,
    int GoldenCaseCount,
    int PassedAssertionCount,
    int FailedAssertionCount,
    int PendingChecklistCount);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewCandidateEditRequest(SparkyReviewPatch Patch, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewCandidateDecisionRequest(string Decision, string? Reason = null);

internal sealed record SparkyTraceReviewTrace(
    Guid RequestId,
    SparkyApiProfile Profile,
    DateTimeOffset FirstRecordedAtUtc,
    DateTimeOffset LastRecordedAtUtc,
    string? Source,
    string? Outcome,
    string? Question,
    string? Answer,
    bool ContentAvailable,
    SparkyReviewStatus ReviewStatus,
    IReadOnlyList<string> FeedbackLabels);

internal sealed record SparkyTraceReviewPreview(
    SparkyApiProfile Profile,
    int MatchedCount,
    int CapturedContentCount,
    int MetadataOnlyCount,
    IReadOnlyDictionary<string, int> CountsByFeedbackLabel,
    IReadOnlyDictionary<string, int> CountsByOutcome,
    IReadOnlyList<SparkyTraceReviewTrace> Traces);

internal sealed record SparkyTraceReviewStatusChange(
    SparkyApiProfile Profile,
    Guid RequestId,
    SparkyReviewStatus Status,
    string Actor = "local-admin",
    string? Note = null,
    Guid? ReviewRunId = null,
    DateTimeOffset? ChangedAtUtc = null);

internal sealed record SparkyTraceReviewStatusAudit(
    Guid AuditId,
    SparkyApiProfile Profile,
    Guid RequestId,
    SparkyReviewStatus? PreviousStatus,
    SparkyReviewStatus Status,
    string Actor,
    string? Note,
    Guid? ReviewRunId,
    DateTimeOffset ChangedAtUtc);

internal sealed record SparkyReviewRunCreateRequest(
    Guid RunId,
    SparkyApiProfile Profile,
    SparkyTraceReviewFilter Filter,
    IReadOnlyList<Guid> SelectedTraceRequestIds,
    string? SourceRevisionId = null,
    string? SourceBundleVersion = null,
    string? TargetDevRevisionId = null,
    string? TargetDevBundleVersion = null,
    string Actor = "local-admin",
    DateTimeOffset? CreatedAtUtc = null);

internal sealed record SparkyReviewRun(
    Guid RunId,
    SparkyApiProfile Profile,
    SparkyReviewRunStatus Status,
    SparkyTraceReviewFilter Filter,
    IReadOnlyList<Guid> SelectedTraceRequestIds,
    string? SourceRevisionId,
    string? SourceBundleVersion,
    string? TargetDevRevisionId,
    string? TargetDevBundleVersion,
    int CompletedGroupCount,
    int TotalGroupCount,
    string? FailureCode,
    bool CancelRequested,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? StartedAtUtc = null,
    DateTimeOffset? CompletedAtUtc = null);

internal sealed record SparkyReviewRunUpdate(
    Guid RunId,
    SparkyApiProfile Profile,
    SparkyReviewRunStatus Status,
    int CompletedGroupCount,
    int TotalGroupCount,
    string? FailureCode = null,
    bool? CancelRequested = null,
    DateTimeOffset? UpdatedAtUtc = null,
    DateTimeOffset? StartedAtUtc = null,
    DateTimeOffset? CompletedAtUtc = null);

internal sealed record SparkyReviewGroup(
    Guid GroupId,
    Guid RunId,
    SparkyApiProfile Profile,
    string Signature,
    string Status,
    IReadOnlyList<Guid> TraceRequestIds,
    string? DiagnosisJson,
    int Attempt,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? FailureCode = null,
    string? SourceRevisionId = null,
    string? SourceBundleVersion = null,
    bool SourceVersionsCaptured = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyTraceReviewStartRequest(
    SparkyTraceReviewFilter Filter,
    IReadOnlyList<Guid> SelectedTraceRequestIds,
    IReadOnlyList<IReadOnlyList<Guid>>? Groups = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyTraceReviewMembershipRequest(IReadOnlyList<IReadOnlyList<Guid>> Groups);

internal sealed record SparkyReviewRunDetails(SparkyReviewRun Run, IReadOnlyList<SparkyReviewGroup> Groups);

internal sealed record SparkyReviewTraceDiagnostic(
    Guid RequestId,
    SparkyApiProfile Profile,
    string? SourceRevisionId,
    string? SourceBundleVersion,
    SparkyRouteDecisionDiagnostics? RouteDecision,
    string? EffectiveIntent,
    string? EffectiveFocus,
    string? ResolverCategory,
    string? ResolverOutcome,
    IReadOnlyList<string>? SelectedSourceIds,
    bool ContentAvailable);

internal enum SparkyReviewDiagnosisCategory
{
    SupportedProfileCorrection,
    NeedsOperatorExpectation,
    NeedsCodeCapability,
    NeedsSourceDataOrKnowledgeUpdate,
    InsufficientTraceEvidence,
    InfrastructureOrDeliveryIssue
}

internal enum SparkyReviewConfidence
{
    Low,
    Medium,
    High
}

internal sealed record SparkyReviewEvidenceReference(string Kind, string Reference, string Detail);

internal sealed record SparkyReviewDiagnosis(
    SparkyReviewDiagnosisCategory Category,
    string Summary,
    SparkyReviewConfidence Confidence,
    IReadOnlyList<SparkyReviewEvidenceReference> EvidenceReferences,
    string NextStep);

internal sealed record SparkyReviewTraceEvidence(
    string Reference,
    bool ContentAvailable,
    string? Question,
    string? Answer,
    string? RouteSource,
    string? RouteReason,
    string? EffectiveIntent,
    string? EffectiveFocus,
    string? SearchQuery,
    string? ResolverCategory,
    string? ResolverOutcome,
    IReadOnlyList<string> SelectedSourceIds,
    IReadOnlyList<SparkyReviewSelectedEvidence>? SelectedEvidence = null);

internal sealed record SparkyReviewSelectedEvidence(string SourceId, string Text);

internal sealed record SparkyReviewAnalyzerInput(
    SparkyApiProfile SourceProfile,
    string? SourceRevisionId,
    string? SourceBundleVersion,
    string? TargetDevRevisionId,
    string? TargetDevBundleVersion,
    IReadOnlyList<SparkyReviewTraceEvidence> Traces);

internal sealed record SparkyReviewAnalysisResult(
    SparkyReviewDiagnosis Diagnosis,
    IReadOnlyList<SparkyReviewCandidateProposal>? Candidates = null);

internal sealed record SparkyReviewCandidateProposal(
    SparkyReviewPatch Patch,
    string Rationale,
    SparkyReviewConfidence Confidence,
    IReadOnlyList<SparkyReviewEvidenceReference> EvidenceReferences,
    SparkyGoldenExpectation? SuggestedExpectations = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SparkyRouteAliasPatch), "route_alias")]
[JsonDerivedType(typeof(SparkyEntityAliasPatch), "entity_alias")]
[JsonDerivedType(typeof(SparkyRetrievalSettingsPatch), "retrieval_settings")]
[JsonDerivedType(typeof(SparkyAnswerGenerationSettingsPatch), "answer_generation_settings")]
internal abstract record SparkyReviewPatch;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyRouteAliasPatch(SparkyRouteAlias Alias) : SparkyReviewPatch;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyEntityAliasPatch(
    string Phrase,
    string EntityKind,
    int LanguageId,
    string CanonicalDefinitionName) : SparkyReviewPatch;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyRetrievalSettingsPatch(SparkyRetrievalSettings Settings) : SparkyReviewPatch;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyAnswerGenerationSettingsPatch(double? Temperature, double? TopP) : SparkyReviewPatch;

internal sealed record SparkyReviewCandidateProvenance(
    SparkyApiProfile SourceProfile,
    string? SourceRevisionId,
    string? SourceBundleVersion,
    string? TargetDevRevisionId,
    string? TargetDevBundleVersion,
    SparkyReviewConfidence Confidence,
    IReadOnlyList<SparkyReviewEvidenceReference> EvidenceReferences,
    string Rationale);

internal interface ISparkyTraceReviewAnalyzer
{
    Task<SparkyReviewAnalysisResult> AnalyzeGroupAsync(
        SparkyReviewAnalyzerInput input,
        CancellationToken cancellationToken = default);
}

internal sealed record SparkyReviewCandidate(
    Guid CandidateId,
    Guid RunId,
    Guid GroupId,
    SparkyApiProfile Profile,
    SparkyReviewCandidateStatus Status,
    string PatchJson,
    string ProvenanceJson,
    string? ExpectationsJson,
    string? OperatorDecision,
    string? OperatorReason,
    Guid? ReplayId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    bool ExpectationsReviewed = false);

internal sealed record SparkyReplayAssertion(
    string Name,
    string Expected,
    string? Actual,
    bool? Passed,
    bool RequiresOperatorChecklist = false,
    bool? OperatorVerdict = null);

internal sealed record SparkyReviewChecklistVerdictRequest(Guid CaseId, bool Passed, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SparkyReviewCandidateApplyRequest(IReadOnlyList<Guid> CandidateIds, string Reason);

internal sealed record SparkyReviewCandidateApplyResult(
    string? DraftRevisionId,
    Guid CombinedReplayId,
    IReadOnlyList<Guid> AppliedCandidateIds,
    string TargetBaseRevisionId,
    SparkyReviewCandidateStatus Status,
    int FailedAssertionCount,
    int PendingChecklistCount)
{
    public bool Applied => DraftRevisionId is not null;
}

internal sealed record SparkyGoldenExpectation(
    string? ExpectedIntent,
    IReadOnlyList<string> ExpectedProperties,
    IReadOnlyList<SparkyEvaluationTurn>? Turns = null,
    string? Note = null);

internal sealed record SparkyGoldenEvaluationRevision(
    Guid GoldenId,
    int RevisionNumber,
    SparkyApiProfile Profile,
    Guid ExampleId,
    Guid? PreviousExampleId,
    bool IsCurrent,
    string Action,
    string Actor,
    string? Reason,
    DateTimeOffset CreatedAtUtc);

internal interface ISparkyTraceReviewRepository
{
    Task<SparkyTraceReviewPreview> PreviewTraceReviewAsync(SparkyTraceReviewFilter filter, CancellationToken cancellationToken = default);
    Task<SparkyReviewStatus> GetTraceReviewStatusAsync(Guid requestId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task<SparkyTraceReviewStatusAudit> SetTraceReviewStatusAsync(SparkyTraceReviewStatusChange change, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SparkyTraceReviewStatusAudit>> GetTraceReviewStatusHistoryAsync(Guid requestId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task<SparkyReviewRun> CreateReviewRunAsync(SparkyReviewRunCreateRequest request, CancellationToken cancellationToken = default);
    Task<SparkyReviewRun> CreateReviewRunWithGroupsAsync(SparkyReviewRunCreateRequest request, IReadOnlyList<SparkyReviewGroup> groups, CancellationToken cancellationToken = default);
    Task<SparkyReviewRun?> GetReviewRunAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SparkyReviewRun>> GetReviewRunsAsync(SparkyApiProfile profile, int limit = 50, CancellationToken cancellationToken = default);
    Task UpdateReviewRunAsync(SparkyReviewRunUpdate update, CancellationToken cancellationToken = default);
    Task RecoverInterruptedRunsAsync(CancellationToken cancellationToken = default);
    Task SaveReviewGroupAsync(SparkyReviewGroup group, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SparkyReviewGroup>> GetReviewGroupsAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task SaveReviewCandidateAsync(SparkyReviewCandidate candidate, CancellationToken cancellationToken = default);
    Task DeleteReviewCandidatesAsync(Guid runId, Guid groupId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SparkyReviewCandidate>> GetReviewCandidatesAsync(Guid runId, Guid groupId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task<SparkyGoldenEvaluationRevision> MarkEvaluationGoldenAsync(Guid exampleId, SparkyApiProfile profile, string reason, string actor = "local-admin", CancellationToken cancellationToken = default);
    Task<SparkyGoldenEvaluationRevision> CreateGoldenSuccessorAsync(Guid previousExampleId, SparkyApiProfile profile, SparkyGoldenExpectation expectation, string reason, string actor = "local-admin", CancellationToken cancellationToken = default);
    Task<bool> UnmarkEvaluationGoldenAsync(Guid exampleId, SparkyApiProfile profile, string reason, string actor = "local-admin", CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SparkyGoldenEvaluationRevision>> GetGoldenRevisionHistoryAsync(Guid goldenId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SparkyGoldenEvaluationRevision>> GetGoldenRevisionHistoryForExampleAsync(Guid exampleId, SparkyApiProfile profile, CancellationToken cancellationToken = default);
}
