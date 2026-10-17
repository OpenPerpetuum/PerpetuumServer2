using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Perpetuum.ItemStatsExporter;

internal sealed class SparkyTraceReviewService
{
    private const int MaximumSelectedEvidence = 5;
    private const int MaximumEvidenceCharacters = 2_000;
    private static readonly JsonSerializerOptions DiagnosisJsonOptions = CreateDiagnosisJsonOptions();
    private static readonly JsonSerializerOptions CandidateJsonOptions = CreateCandidateJsonOptions();
    private readonly SparkyTraceStore _store;
    private readonly Func<SparkyApiProfile, SparkyProfileSnapshot?> _snapshotProvider;
    private readonly Func<SparkyProfileSnapshot?> _devTargetSnapshotProvider;
    private readonly SparkyReplayService? _replayService;
    private readonly SparkyProfileManager? _profileManager;

    public SparkyTraceReviewService(
        SparkyTraceStore store,
        Func<SparkyApiProfile, SparkyProfileSnapshot?> snapshotProvider,
        SparkyReplayService? replayService = null,
        Func<SparkyProfileSnapshot?>? devTargetSnapshotProvider = null,
        SparkyProfileManager? profileManager = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
        _replayService = replayService;
        _devTargetSnapshotProvider = devTargetSnapshotProvider ?? (() => _snapshotProvider(SparkyApiProfile.Dev));
        _profileManager = profileManager;
    }

    public Task<SparkyTraceReviewPreview> PreviewAsync(SparkyTraceReviewFilter filter, CancellationToken cancellationToken = default) =>
        _store.PreviewTraceReviewAsync(filter, cancellationToken);

    public Task<SparkyTraceReviewStatusAudit> SetTraceStatusAsync(
        SparkyTraceReviewStatusChange change,
        CancellationToken cancellationToken = default) =>
        _store.SetTraceReviewStatusAsync(change, cancellationToken);

    public async Task<SparkyReviewRunDetails> StartAsync(
        SparkyTraceReviewStartRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateStartRequest(request);
        SparkyTraceReviewPreview preview = await _store.PreviewTraceReviewAsync(request.Filter, cancellationToken).ConfigureAwait(false);
        HashSet<Guid> previewIds = preview.Traces
            .Where(trace => trace.ReviewStatus == SparkyReviewStatus.New)
            .Select(trace => trace.RequestId)
            .ToHashSet();
        if (request.SelectedTraceRequestIds.Any(requestId => !previewIds.Contains(requestId)))
            throw new InvalidOperationException("Every selected trace must still match the preview filter and be New.");

        SparkyProfileSnapshot? target = _devTargetSnapshotProvider();
        if (target is not null && target.Profile != SparkyApiProfile.Dev)
            throw new InvalidOperationException("The review target must be a Dev profile snapshot.");

        IReadOnlyList<SparkyTraceTimeline> timelines = await LoadTimelinesAsync(request.Filter.Profile, request.SelectedTraceRequestIds, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SparkyReviewTraceDiagnostic> diagnostics = BuildDiagnostics(timelines);
        Guid runId = Guid.NewGuid();
        IReadOnlyList<SparkyReviewGroup> groups = request.Groups is { Count: > 0 }
            ? BuildMembershipGroups(runId, diagnostics, request.Groups, DateTimeOffset.UtcNow)
            : GroupDiagnostics(runId, diagnostics, DateTimeOffset.UtcNow);
        var runRequest = new SparkyReviewRunCreateRequest(
            runId,
            request.Filter.Profile,
            request.Filter,
            request.SelectedTraceRequestIds,
            GetSingleValue(timelines.SelectMany(timeline => timeline.Events).Select(traceEvent => traceEvent.ConfigRevision)),
            GetSingleValue(timelines.SelectMany(timeline => timeline.Events).Select(traceEvent => traceEvent.BundleVersion)),
            target?.RevisionId,
            target?.BundleVersion);
        SparkyReviewRun run = await _store.CreateReviewRunWithGroupsAsync(runRequest, groups, cancellationToken).ConfigureAwait(false);
        run = run with { TotalGroupCount = groups.Count };
        await _store.UpdateReviewRunAsync(new SparkyReviewRunUpdate(run.RunId, run.Profile, run.Status, 0, groups.Count,
            UpdatedAtUtc: DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
        return new SparkyReviewRunDetails(run, groups);
    }

    public async Task<SparkyReviewRunDetails?> GetRunAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken = default)
    {
        SparkyReviewRun? run = await _store.GetReviewRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        return run is null
            ? null
            : new SparkyReviewRunDetails(run, await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false));
    }

    public Task<IReadOnlyList<SparkyReviewRun>> GetRunsAsync(SparkyApiProfile profile, int limit = 50, CancellationToken cancellationToken = default) =>
        _store.GetReviewRunsAsync(profile, limit, cancellationToken);

    public async Task CancelAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken = default)
    {
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (run.Status == SparkyReviewRunStatus.Queued)
        {
            await _store.UpdateReviewRunAsync(new SparkyReviewRunUpdate(run.RunId, run.Profile, SparkyReviewRunStatus.Cancelled,
                run.CompletedGroupCount, run.TotalGroupCount, CancelRequested: true, UpdatedAtUtc: DateTimeOffset.UtcNow,
                CompletedAtUtc: DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (run.Status != SparkyReviewRunStatus.Running)
            throw new InvalidOperationException("Only queued or running review runs can be cancelled.");
        await _store.UpdateReviewRunAsync(new SparkyReviewRunUpdate(run.RunId, run.Profile, run.Status,
            run.CompletedGroupCount, run.TotalGroupCount, CancelRequested: true, UpdatedAtUtc: DateTimeOffset.UtcNow), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<SparkyReviewRunDetails> ResumeAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken = default)
    {
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (run.Status != SparkyReviewRunStatus.Interrupted)
            throw new InvalidOperationException("Only interrupted review runs can be resumed.");
        if (!IsTargetCurrent(run))
            throw new InvalidOperationException("The Dev draft or active profile changed; start a new review run to revalidate against the new target.");

        IReadOnlyList<SparkyReviewGroup> groups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        foreach (SparkyReviewGroup group in groups.Where(group => group.Status is "Failed" or "Analyzing"))
            await _store.SaveReviewGroupAsync(group with { Status = "Pending", DiagnosisJson = null, FailureCode = null, UpdatedAtUtc = DateTimeOffset.UtcNow }, cancellationToken)
                .ConfigureAwait(false);
        int completed = groups.Count(group => group.Status is "Diagnosed" or "MetadataOnly");
        await _store.UpdateReviewRunAsync(new SparkyReviewRunUpdate(runId, profile, SparkyReviewRunStatus.Queued,
            completed, groups.Count(group => group.Status != "Superseded"), FailureCode: null, CancelRequested: false,
            UpdatedAtUtc: DateTimeOffset.UtcNow, CompletedAtUtc: null), cancellationToken).ConfigureAwait(false);
        return (await GetRunAsync(runId, profile, cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<SparkyReviewRunDetails> UpdateGroupMembershipAsync(
        Guid runId,
        SparkyApiProfile profile,
        SparkyTraceReviewMembershipRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request?.Groups is null)
            throw new ArgumentException("A group membership partition is required.", nameof(request));
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (run.Status is not (SparkyReviewRunStatus.Queued or SparkyReviewRunStatus.Interrupted))
            throw new InvalidOperationException("Group membership can only be changed before a review run completes.");
        IReadOnlyList<SparkyTraceTimeline> timelines = await LoadTimelinesAsync(profile, run.SelectedTraceRequestIds, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SparkyReviewTraceDiagnostic> diagnostics = BuildDiagnostics(timelines);
        IReadOnlyList<SparkyReviewGroup> updatedGroups = BuildMembershipGroups(runId, diagnostics, request.Groups, DateTimeOffset.UtcNow);
        IReadOnlyList<SparkyReviewGroup> priorGroups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        foreach (SparkyReviewGroup oldGroup in priorGroups.Where(group => group.Status != "Superseded"))
            await _store.SaveReviewGroupAsync(oldGroup with { Status = "Superseded", DiagnosisJson = null, FailureCode = null, UpdatedAtUtc = DateTimeOffset.UtcNow }, cancellationToken)
                .ConfigureAwait(false);
        foreach (SparkyReviewGroup group in updatedGroups)
            await _store.SaveReviewGroupAsync(group, cancellationToken).ConfigureAwait(false);
        int total = updatedGroups.Count;
        if (run.Status == SparkyReviewRunStatus.Interrupted)
            await _store.UpdateReviewRunAsync(new SparkyReviewRunUpdate(runId, profile, SparkyReviewRunStatus.Queued,
                0, total, FailureCode: null, CancelRequested: false, UpdatedAtUtc: DateTimeOffset.UtcNow, CompletedAtUtc: null), cancellationToken)
                .ConfigureAwait(false);
        else
            await _store.UpdateReviewRunAsync(new SparkyReviewRunUpdate(runId, profile, run.Status,
                0, total, UpdatedAtUtc: DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
        return (await GetRunAsync(runId, profile, cancellationToken).ConfigureAwait(false))!;
    }

    internal bool IsTargetCurrent(SparkyReviewRun run)
    {
        SparkyProfileSnapshot? target = _devTargetSnapshotProvider();
        return target is null
            ? run.TargetDevRevisionId is null && run.TargetDevBundleVersion is null
            : string.Equals(target.RevisionId, run.TargetDevRevisionId, StringComparison.Ordinal) &&
              string.Equals(target.BundleVersion, run.TargetDevBundleVersion, StringComparison.Ordinal);
    }

    internal int GetProfileConcurrencyLimit(SparkyApiProfile profile) =>
        _snapshotProvider(profile)?.Configuration.MaxConcurrentRequests ?? 1;

    internal async Task<IReadOnlyList<SparkyReviewCandidate>> CreateCandidatesAsync(
        SparkyReviewRun run,
        SparkyReviewGroup group,
        IReadOnlyList<SparkyReviewCandidateProposal>? proposals,
        CancellationToken cancellationToken)
    {
        if (proposals is not { Count: > 0 and <= 3 })
            return [];

        SparkyProfileSnapshot? target = _devTargetSnapshotProvider();
        if (target is null || target.Profile != SparkyApiProfile.Dev ||
            !string.Equals(target.RevisionId, run.TargetDevRevisionId, StringComparison.Ordinal) ||
            !string.Equals(target.BundleVersion, run.TargetDevBundleVersion, StringComparison.Ordinal))
            return [];

        var candidates = new List<SparkyReviewCandidate>(proposals.Count);
        foreach (SparkyReviewCandidateProposal proposal in proposals)
        {
            if (!SparkyTraceReviewValidator.TryValidatePatch(proposal.Patch, target, out _))
                return [];

            var provenance = new SparkyReviewCandidateProvenance(
                run.Profile,
                group.SourceVersionsCaptured ? group.SourceRevisionId : run.SourceRevisionId,
                group.SourceVersionsCaptured ? group.SourceBundleVersion : run.SourceBundleVersion,
                target.RevisionId,
                target.BundleVersion,
                proposal.Confidence,
                proposal.EvidenceReferences,
                proposal.Rationale);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            candidates.Add(new SparkyReviewCandidate(
                Guid.NewGuid(),
                run.RunId,
                group.GroupId,
                run.Profile,
                SparkyReviewCandidateStatus.NeedsExpectations,
                JsonSerializer.Serialize<SparkyReviewPatch>(proposal.Patch, CandidateJsonOptions),
                JsonSerializer.Serialize(provenance, CandidateJsonOptions),
                proposal.SuggestedExpectations is null
                    ? null
                    : JsonSerializer.Serialize(proposal.SuggestedExpectations, CandidateJsonOptions),
                null,
                null,
                null,
                now,
                now,
                ExpectationsReviewed: false));
        }

        foreach (SparkyReviewCandidate candidate in candidates)
            await _store.SaveReviewCandidateAsync(candidate, cancellationToken).ConfigureAwait(false);
        return candidates;
    }

    public async Task<IReadOnlyList<SparkyReviewCandidate>> GetCandidatesAsync(
        Guid runId,
        Guid groupId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty || groupId == Guid.Empty || profile is not (SparkyApiProfile.Dev or SparkyApiProfile.Live))
            throw new ArgumentException("A valid profile, review run, and group are required.");
        SparkyReviewRun? run = await _store.GetReviewRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (run is null)
            throw new KeyNotFoundException("The review run does not exist.");
        IReadOnlyList<SparkyReviewGroup> groups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (!groups.Any(group => group.GroupId == groupId && group.Status != "Superseded"))
            throw new KeyNotFoundException("The review group does not exist.");
        IReadOnlyList<SparkyReviewCandidate> candidates = await _store.GetReviewCandidatesAsync(
            runId, groupId, profile, cancellationToken).ConfigureAwait(false);
        return await MarkCandidatesStaleIfTargetChangedAsync(run, candidates, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SparkyReviewCandidate>> GetRunCandidatesAsync(
        Guid runId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SparkyReviewGroup> groups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        var candidates = new List<SparkyReviewCandidate>();
        foreach (SparkyReviewGroup group in groups.Where(value => value.Status != "Superseded"))
            candidates.AddRange(await _store.GetReviewCandidatesAsync(runId, group.GroupId, profile, cancellationToken).ConfigureAwait(false));
        return await MarkCandidatesStaleIfTargetChangedAsync(run, candidates, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<SparkyReviewCandidate>> MarkCandidatesStaleIfTargetChangedAsync(
        SparkyReviewRun run,
        IReadOnlyList<SparkyReviewCandidate> candidates,
        CancellationToken cancellationToken)
    {
        if (IsTargetCurrent(run))
            return candidates;

        var updated = new List<SparkyReviewCandidate>(candidates.Count);
        foreach (SparkyReviewCandidate candidate in candidates)
        {
            // Preserve completed decisions in the audit record. An accepted proposal that has
            // not been applied is still actionable, so stale it when its Dev base changes.
            bool completedDecision = candidate.Status is SparkyReviewCandidateStatus.Rejected or
                SparkyReviewCandidateStatus.Deferred or SparkyReviewCandidateStatus.Stale ||
                candidate.Status == SparkyReviewCandidateStatus.Accepted &&
                string.Equals(candidate.OperatorDecision, "applied", StringComparison.Ordinal);
            if (completedDecision)
            {
                updated.Add(candidate);
                continue;
            }

            SparkyReviewCandidate stale = candidate with
            {
                Status = SparkyReviewCandidateStatus.Stale,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            await _store.SaveReviewCandidateAsync(stale, cancellationToken).ConfigureAwait(false);
            updated.Add(stale);
        }
        return updated;
    }

    public async Task<SparkyReviewCandidate> EditCandidateAsync(
        Guid runId,
        Guid groupId,
        Guid candidateId,
        SparkyApiProfile profile,
        SparkyReviewCandidateEditRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        ValidateOperatorReason(request.Reason);
        SparkyReviewCandidate candidate = await RequireCandidateAsync(runId, groupId, candidateId, profile, cancellationToken).ConfigureAwait(false);
        if (candidate.Status is not (SparkyReviewCandidateStatus.Proposed or SparkyReviewCandidateStatus.NeedsExpectations or
            SparkyReviewCandidateStatus.Blocked or SparkyReviewCandidateStatus.Regression))
            throw new InvalidOperationException("This candidate can no longer be edited.");
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (!IsTargetCurrent(run))
            throw new InvalidOperationException("The Dev draft or active profile changed; start a new review run to edit against the current target.");
        SparkyProfileSnapshot target = _devTargetSnapshotProvider()!;
        if (!SparkyTraceReviewValidator.TryValidatePatch(request.Patch, target, out IReadOnlyList<string> errors))
            throw new ArgumentException(string.Join(" ", errors), nameof(request));

        SparkyReviewCandidate updated = candidate with
        {
            Status = SparkyReviewCandidateStatus.NeedsExpectations,
            PatchJson = JsonSerializer.Serialize<SparkyReviewPatch>(request.Patch, CandidateJsonOptions),
            ExpectationsJson = null,
            ExpectationsReviewed = false,
            OperatorDecision = "edited",
            OperatorReason = request.Reason.Trim(),
            ReplayId = null,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _store.SaveReviewCandidateAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<SparkyReviewCandidate> SetCandidateExpectationsAsync(
        Guid runId,
        Guid groupId,
        Guid candidateId,
        SparkyApiProfile profile,
        SparkyReviewCandidateExpectationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        ValidateOperatorReason(request.Reason);
        SparkyReviewCandidate candidate = await RequireCandidateAsync(runId, groupId, candidateId, profile, cancellationToken).ConfigureAwait(false);
        if (candidate.Status is SparkyReviewCandidateStatus.Accepted or SparkyReviewCandidateStatus.Rejected or SparkyReviewCandidateStatus.Deferred)
            throw new InvalidOperationException("A terminal candidate cannot have its expectations changed.");
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (!IsTargetCurrent(run))
            throw new InvalidOperationException("The Dev draft or active profile changed; start a new review run to update expectations.");

        SparkyProfileSnapshot? target = _devTargetSnapshotProvider();
        if (target is null || !SparkyTraceReviewValidator.TryValidatePatch(
                JsonSerializer.Deserialize<SparkyReviewPatch>(candidate.PatchJson, CandidateJsonOptions)!, target, out _))
            throw new InvalidOperationException("The current Dev target is unavailable or the candidate patch is no longer valid.");

        IReadOnlyList<SparkyReviewGroup> groups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        SparkyReviewGroup group = groups.SingleOrDefault(value => value.GroupId == groupId && value.Status != "Superseded")
            ?? throw new KeyNotFoundException("The review group does not exist.");
        await ValidateCandidateExpectationsAsync(group, request.Expectations, cancellationToken).ConfigureAwait(false);

        SparkyReviewCandidate updated = candidate with
        {
            Status = SparkyReviewCandidateStatus.Proposed,
            ExpectationsJson = JsonSerializer.Serialize(request.Expectations, CandidateJsonOptions),
            ExpectationsReviewed = true,
            OperatorDecision = "expectations_reviewed",
            OperatorReason = request.Reason.Trim(),
            ReplayId = null,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _store.SaveReviewCandidateAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    private async Task ValidateCandidateExpectationsAsync(
        SparkyReviewGroup group,
        SparkyReviewCandidateExpectations? expectations,
        CancellationToken cancellationToken)
    {
        if (expectations?.AffectedCases is not { Count: > 0 and <= SparkyTraceReviewLimits.MaximumTracesPerRun } affectedCases ||
            expectations.GoldenExampleIds is null ||
            expectations.GoldenChecklistPassed is { Count: > 0 } ||
            expectations.GoldenChecklistReasons is { Count: > 0 } ||
            affectedCases.Any(value => value is null || value.TraceRequestId == Guid.Empty || value.Turns is null) ||
            affectedCases.Select(value => value.TraceRequestId).Distinct().Count() != affectedCases.Count ||
            !affectedCases.Select(value => value.TraceRequestId).ToHashSet().SetEquals(group.TraceRequestIds) ||
            expectations.GoldenExampleIds.Any(id => id == Guid.Empty) ||
            expectations.GoldenExampleIds.Distinct().Count() != expectations.GoldenExampleIds.Count ||
            affectedCases.Any(value => value.ChecklistPassed is not null || value.ChecklistReason is not null))
            throw new ArgumentException("Expectations must cover each affected trace exactly once and use distinct golden examples.", nameof(expectations));

        IReadOnlyList<SparkyTraceTimeline> timelines = await LoadTimelinesAsync(
            group.Profile, group.TraceRequestIds, cancellationToken).ConfigureAwait(false);
        var latestQuestionByTrace = new Dictionary<Guid, string>();
        foreach (SparkyTraceTimeline timeline in timelines)
        {
            SparkyTraceEvent? latest = timeline.Events
                .Where(value => value.Source == "AI" && !string.IsNullOrWhiteSpace(value.Question))
                .OrderBy(value => value.RecordedAtUtc).ThenBy(value => value.EventId)
                .LastOrDefault();
            if (latest?.Question is null)
                throw new InvalidOperationException("Every affected trace must retain its captured question content.");
            latestQuestionByTrace[timeline.RequestId] = latest.Question;
        }

        foreach (SparkyReviewTraceExpectation affectedCase in affectedCases)
        {
            if (!SparkyEvaluationValidator.TryValidate(
                    new SparkyEvaluationExampleRequest(Guid.NewGuid(), null, [], affectedCase.Turns), out _) ||
                !string.Equals(affectedCase.Turns[^1].Question,
                    latestQuestionByTrace[affectedCase.TraceRequestId], StringComparison.Ordinal))
                throw new ArgumentException("Every affected case needs valid turns ending with its exact captured question.", nameof(expectations));
        }

        if (expectations.GoldenExampleIds.Count == 0)
            return;
        IReadOnlyList<SparkyEvaluationExample> examples = await _store.GetEvaluationExamplesAsync(
            SparkyApiProfile.Dev, SparkyReplayService.MaximumExamples, cancellationToken).ConfigureAwait(false);
        var goldenIds = examples.Where(example => example.IsGolden).Select(example => example.ExampleId).ToHashSet();
        if (expectations.GoldenExampleIds.Any(id => !goldenIds.Contains(id)))
            throw new ArgumentException("Selected regression cases must be current golden examples in the source profile.", nameof(expectations));
    }

    public async Task<SparkyReviewCandidate> DecideCandidateAsync(
        Guid runId,
        Guid groupId,
        Guid candidateId,
        SparkyApiProfile profile,
        SparkyReviewCandidateDecisionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.Decision is not ("accept" or "reject" or "defer") ||
            request.Reason is { Length: > 1_000 } || request.Reason?.Any(char.IsControl) == true)
            throw new ArgumentException("The candidate decision is invalid.", nameof(request));
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SparkyReviewGroup> groups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (!groups.Any(group => group.GroupId == groupId && group.Status != "Superseded"))
            throw new KeyNotFoundException("The review group does not exist.");
        IReadOnlyList<SparkyReviewCandidate> storedCandidates = await _store.GetReviewCandidatesAsync(
            runId, groupId, profile, cancellationToken).ConfigureAwait(false);
        SparkyReviewCandidate candidate = storedCandidates.SingleOrDefault(value => value.CandidateId == candidateId)
            ?? throw new KeyNotFoundException("The review candidate does not exist.");
        if (candidate.Status is SparkyReviewCandidateStatus.Accepted or SparkyReviewCandidateStatus.Rejected or SparkyReviewCandidateStatus.Deferred)
            throw new InvalidOperationException("The candidate already has a terminal decision.");
        if (request.Decision == "accept" && !IsTargetCurrent(run))
        {
            if (candidate.Status != SparkyReviewCandidateStatus.Stale)
                await _store.SaveReviewCandidateAsync(candidate with
                {
                    Status = SparkyReviewCandidateStatus.Stale,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                }, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The Dev draft or active profile changed; this candidate is stale and must be reviewed against the current target.");
        }
        if (request.Decision == "accept" &&
            (candidate.Status != SparkyReviewCandidateStatus.Validated || !candidate.ExpectationsReviewed))
            throw new InvalidOperationException("A candidate can be accepted only after reviewed expectations and a passing replay.");
        SparkyReviewCandidateStatus status = request.Decision switch
        {
            "accept" => SparkyReviewCandidateStatus.Accepted,
            "reject" => SparkyReviewCandidateStatus.Rejected,
            "defer" => SparkyReviewCandidateStatus.Deferred,
            _ => throw new ArgumentException("The candidate decision is invalid.", nameof(request))
        };
        SparkyReviewCandidate updated = candidate with
        {
            Status = status,
            OperatorDecision = request.Decision,
            OperatorReason = request.Reason?.Trim(),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _store.SaveReviewCandidateAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<SparkyReviewCandidateReplaySummary> RunCandidateReplayAsync(
        Guid runId,
        Guid groupId,
        Guid candidateId,
        SparkyApiProfile profile,
        SparkyReviewCandidateReplayRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.LiveKnowledgeFixtureId is not (null or SparkyLiveKnowledgeFixtures.SeasonSampleV1))
            throw new ArgumentException("The candidate replay request is invalid.", nameof(request));
        if (_replayService is null)
            throw new InvalidOperationException("review_replay_unavailable");

        SparkyReviewCandidate candidate = await RequireCandidateAsync(runId, groupId, candidateId, profile, cancellationToken).ConfigureAwait(false);
        if (candidate.Status is SparkyReviewCandidateStatus.Accepted or SparkyReviewCandidateStatus.Rejected or SparkyReviewCandidateStatus.Deferred)
            throw new InvalidOperationException("A terminal candidate cannot be replayed.");
        if (!candidate.ExpectationsReviewed || candidate.ExpectationsJson is null)
            throw new InvalidOperationException("Reviewed expectations are required before replay.");
        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (!IsTargetCurrent(run))
            throw new InvalidOperationException("The Dev draft or active profile changed; start a new review run before replay.");

        SparkyReviewCandidateExpectations expectations;
        SparkyReviewPatch patch;
        try
        {
            expectations = JsonSerializer.Deserialize<SparkyReviewCandidateExpectations>(candidate.ExpectationsJson, CandidateJsonOptions)
                ?? throw new JsonException();
            patch = JsonSerializer.Deserialize<SparkyReviewPatch>(candidate.PatchJson, CandidateJsonOptions)
                ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The candidate expectation or patch data is invalid.");
        }

        SparkyProfileSnapshot target = _devTargetSnapshotProvider()
            ?? throw new InvalidOperationException("The current Dev target is unavailable.");
        if (!SparkyTraceReviewValidator.TryApplyPatch(patch, target, out SparkyProfileDraft? candidateConfiguration, out IReadOnlyList<string> patchErrors))
            throw new InvalidOperationException("The candidate patch is no longer valid: " + string.Join(" ", patchErrors));

        IReadOnlyList<SparkyEvaluationExample> availableExamples = expectations.GoldenExampleIds.Count == 0
            ? []
            : await _store.GetEvaluationExamplesAsync(SparkyApiProfile.Dev, SparkyReplayService.MaximumExamples, cancellationToken).ConfigureAwait(false);
        var examplesById = availableExamples.Where(example => example.IsGolden).ToDictionary(example => example.ExampleId);
        if (expectations.GoldenExampleIds.Any(id => !examplesById.ContainsKey(id)))
            throw new InvalidOperationException("A selected golden case is no longer a current golden example.");

        var replayCases = new List<SparkyReviewReplayCase>(expectations.AffectedCases.Count + expectations.GoldenExampleIds.Count);
        replayCases.AddRange(expectations.AffectedCases.Select(affected => new SparkyReviewReplayCase(
            affected.TraceRequestId,
            affected.Turns,
            IsGolden: false,
            affected.ChecklistPassed)));
        foreach (Guid exampleId in expectations.GoldenExampleIds)
        {
            SparkyEvaluationExample example = examplesById[exampleId];
            IReadOnlyList<SparkyEvaluationTurn> turns = ResolveEvaluationTurns(example);
            bool? checklistPassed = expectations.GoldenChecklistPassed?.TryGetValue(exampleId, out bool passed) == true ? passed : null;
            replayCases.Add(new SparkyReviewReplayCase(exampleId, turns, IsGolden: true, checklistPassed));
        }

        if (!IsTargetCurrent(run))
            throw new InvalidOperationException("The Dev draft or active profile changed before replay began.");
        DateTimeOffset candidateUpdatedAt = candidate.UpdatedAtUtc;
        string ephemeralRevisionId = "review-" + candidate.CandidateId.ToString("N");
        SparkyReplayRun replay = await _replayService.RunCandidateAsync(
            run.TargetDevRevisionId!, ephemeralRevisionId, candidateConfiguration!, replayCases,
            request.LiveKnowledgeFixtureId, cancellationToken).ConfigureAwait(false);

        SparkyReviewCandidate current = await RequireCandidateAsync(runId, groupId, candidateId, profile, cancellationToken).ConfigureAwait(false);
        if (current.UpdatedAtUtc != candidateUpdatedAt || !IsTargetCurrent(run))
            throw new InvalidOperationException("The candidate or Dev target changed during replay; replay results were retained but not applied to the candidate.");

        var counts = CountAssertions(replay);
        SparkyReviewCandidateStatus status = counts.Failed > 0
            ? SparkyReviewCandidateStatus.Regression
            : counts.Pending > 0
                ? SparkyReviewCandidateStatus.NeedsExpectations
                : SparkyReviewCandidateStatus.Validated;
        var updated = current with
        {
            Status = status,
            ReplayId = replay.ReplayId,
            OperatorDecision = "replayed",
            OperatorReason = "Candidate replay completed against active Dev, current Dev target, and the ephemeral patch.",
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _store.SaveReviewCandidateAsync(updated, cancellationToken).ConfigureAwait(false);
        return new SparkyReviewCandidateReplaySummary(
            replay.ReplayId, status,
            replay.Results.Count(result => !result.IsGolden),
            replay.Results.Count(result => result.IsGolden),
            counts.Passed,
            counts.Failed,
            counts.Pending);
    }

    public async Task<SparkyReviewCandidateReplaySummary> SetChecklistVerdictAsync(
        Guid runId,
        Guid groupId,
        Guid candidateId,
        SparkyApiProfile profile,
        SparkyReviewChecklistVerdictRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        ValidateOperatorReason(request.Reason);
        if (request.CaseId == Guid.Empty)
            throw new ArgumentException("A valid case ID is required.", nameof(request));
        if (_replayService is null)
            throw new InvalidOperationException("review_replay_unavailable");

        SparkyReviewCandidate candidate = await RequireCandidateAsync(runId, groupId, candidateId, profile, cancellationToken).ConfigureAwait(false);
        if (candidate.ReplayId is not { } replayId || candidate.ExpectationsJson is null || !candidate.ExpectationsReviewed ||
            candidate.Status is SparkyReviewCandidateStatus.Accepted or SparkyReviewCandidateStatus.Rejected or SparkyReviewCandidateStatus.Deferred)
            throw new InvalidOperationException("A non-terminal replayed candidate is required before reviewing a checklist.");
        SparkyReplayRun? replay = await _replayService.GetAsync(replayId, SparkyApiProfile.Dev, cancellationToken).ConfigureAwait(false);
        if (replay is null)
            throw new KeyNotFoundException("The candidate replay does not exist.");
        SparkyReplayComparison? caseResult = replay.Results.SingleOrDefault(result => result.ExampleId == request.CaseId);
        if (caseResult?.Assertions?.Any(assertion => assertion.RequiresOperatorChecklist) != true)
            throw new KeyNotFoundException("The replay case has no pending operator checklist.");

        SparkyReviewCandidateExpectations expectations = JsonSerializer.Deserialize<SparkyReviewCandidateExpectations>(candidate.ExpectationsJson, CandidateJsonOptions)
            ?? throw new InvalidOperationException("The candidate expectations are invalid.");
        SparkyReviewCandidateExpectations updatedExpectations;
        SparkyReviewTraceExpectation? affected = expectations.AffectedCases.SingleOrDefault(value => value.TraceRequestId == request.CaseId);
        if (affected is not null)
        {
            updatedExpectations = expectations with
            {
                AffectedCases = expectations.AffectedCases.Select(value => value.TraceRequestId == request.CaseId
                    ? value with { ChecklistPassed = request.Passed, ChecklistReason = request.Reason.Trim() }
                    : value).ToArray()
            };
        }
        else if (expectations.GoldenExampleIds.Contains(request.CaseId))
        {
            var verdicts = (expectations.GoldenChecklistPassed ?? new Dictionary<Guid, bool>())
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            verdicts[request.CaseId] = request.Passed;
            var reasons = (expectations.GoldenChecklistReasons ?? new Dictionary<Guid, string>())
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            reasons[request.CaseId] = request.Reason.Trim();
            updatedExpectations = expectations with { GoldenChecklistPassed = verdicts, GoldenChecklistReasons = reasons };
        }
        else
        {
            throw new KeyNotFoundException("The replay case is not part of this candidate.");
        }

        SparkyReplayRun updatedReplay = UpdateReplayChecklist(replay, request.CaseId, request.Passed);
        await _store.UpdateReplayAsync(updatedReplay, cancellationToken).ConfigureAwait(false);
        var counts = CountAssertions(updatedReplay);
        SparkyReviewCandidateStatus status = counts.Failed > 0
            ? SparkyReviewCandidateStatus.Regression
            : counts.Pending > 0
                ? SparkyReviewCandidateStatus.NeedsExpectations
                : SparkyReviewCandidateStatus.Validated;
        SparkyReviewCandidate updatedCandidate = candidate with
        {
            Status = status,
            ExpectationsJson = JsonSerializer.Serialize(updatedExpectations, CandidateJsonOptions),
            OperatorDecision = "checklist_reviewed",
            OperatorReason = request.Reason.Trim(),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _store.SaveReviewCandidateAsync(updatedCandidate, cancellationToken).ConfigureAwait(false);
        return new SparkyReviewCandidateReplaySummary(
            updatedReplay.ReplayId,
            status,
            updatedReplay.Results.Count(result => !result.IsGolden),
            updatedReplay.Results.Count(result => result.IsGolden),
            counts.Passed,
            counts.Failed,
            counts.Pending);
    }

    private static IReadOnlyList<SparkyEvaluationTurn> ResolveEvaluationTurns(SparkyEvaluationExample example)
    {
        IReadOnlyList<SparkyEvaluationTurn> turns = example.Turns ??
            SparkyEvaluationValidator.FromLegacy(example.Question, example.ExpectedIntent, example.ExpectedProperties);
        if (turns.Count == 0)
            return turns;
        return turns.Select((turn, index) => index == 0
            ? turn with
            {
                ExpectedIntent = turn.ExpectedIntent ?? example.ExpectedIntent,
                ExpectedProperties = turn.ExpectedProperties is { Count: > 0 } ? turn.ExpectedProperties : example.ExpectedProperties
            }
            : turn).ToArray();
    }

    private static (int Passed, int Failed, int Pending) CountAssertions(SparkyReplayRun replay)
    {
        SparkyReplayAssertion[] assertions = replay.Results.SelectMany(result => result.Assertions ?? []).ToArray();
        return (assertions.Count(assertion => assertion.Passed == true),
            assertions.Count(assertion => assertion.Passed == false),
            assertions.Count(assertion => assertion.RequiresOperatorChecklist && assertion.Passed is null));
    }

    private static SparkyReplayRun UpdateReplayChecklist(SparkyReplayRun replay, Guid caseId, bool passed) =>
        replay with
        {
            Results = replay.Results.Select(result => result.ExampleId != caseId ? result : result with
            {
                Assertions = UpdateAssertions(result.Assertions, passed),
                Turns = result.Turns?.Select(turn => turn with { Assertions = UpdateAssertions(turn.Assertions, passed) }).ToArray()
            }).ToArray()
        };

    private static IReadOnlyList<SparkyReplayAssertion>? UpdateAssertions(
        IReadOnlyList<SparkyReplayAssertion>? assertions,
        bool passed) => assertions?.Select(assertion => assertion.RequiresOperatorChecklist
        ? assertion with { Passed = passed, OperatorVerdict = passed }
        : assertion).ToArray();

    public async Task<SparkyReviewCandidateApplyResult> ApplyCandidatesAsync(
        Guid runId,
        SparkyApiProfile profile,
        SparkyReviewCandidateApplyRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.CandidateIds is not { Count: > 0 and <= 50 } ||
            request.CandidateIds.Any(id => id == Guid.Empty) || request.CandidateIds.Distinct().Count() != request.CandidateIds.Count)
            throw new ArgumentException("Select between one and fifty distinct candidates.", nameof(request));
        ValidateOperatorReason(request.Reason);
        if (request.Reason.Length > 400)
            throw new ArgumentException("The draft audit reason may contain at most 400 characters.", nameof(request));
        if (_replayService is null || _profileManager is null)
            throw new InvalidOperationException("review_replay_unavailable");

        SparkyReviewRun run = await RequireRunAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        if (!IsTargetCurrent(run))
            throw new InvalidOperationException("The Dev draft or active profile changed; start a new review before applying candidates.");
        SparkyProfileSnapshot target = _devTargetSnapshotProvider()
            ?? throw new InvalidOperationException("The current Dev target is unavailable.");
        IReadOnlyList<SparkyReviewGroup> groups = await _store.GetReviewGroupsAsync(runId, profile, cancellationToken).ConfigureAwait(false);
        var candidates = new List<SparkyReviewCandidate>();
        foreach (SparkyReviewGroup group in groups.Where(value => value.Status != "Superseded"))
        {
            IReadOnlyList<SparkyReviewCandidate> groupCandidates = await _store.GetReviewCandidatesAsync(
                runId, group.GroupId, profile, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(groupCandidates.Where(candidate => request.CandidateIds.Contains(candidate.CandidateId)));
        }
        var groupsById = groups.Where(value => value.Status != "Superseded").ToDictionary(value => value.GroupId);
        if (candidates.Count != request.CandidateIds.Count || candidates.Any(candidate =>
                candidate.Status != SparkyReviewCandidateStatus.Accepted || !candidate.ExpectationsReviewed || candidate.ReplayId is null))
            throw new InvalidOperationException("Every selected candidate must be explicitly accepted after a passing individual replay.");

        var patches = new List<SparkyReviewPatch>(candidates.Count);
        var expectationsByCandidate = new List<SparkyReviewCandidateExpectations>(candidates.Count);
        foreach (SparkyReviewCandidate candidate in candidates)
        {
            if (candidate.Profile != profile || candidate.ExpectationsJson is null ||
                !groupsById.TryGetValue(candidate.GroupId, out SparkyReviewGroup? candidateGroup) ||
                !HasCurrentCandidateProvenance(candidate, run, candidateGroup, target))
                throw new InvalidOperationException("A selected candidate has incomplete review provenance.");
            SparkyReplayRun? individualReplay = await _replayService.GetAsync(candidate.ReplayId!.Value, SparkyApiProfile.Dev, cancellationToken).ConfigureAwait(false);
            if (individualReplay is null)
                throw new InvalidOperationException("A selected candidate no longer has a passing replay.");
            var individualCounts = CountAssertions(individualReplay);
            if (individualCounts.Failed > 0 || individualCounts.Pending > 0)
                throw new InvalidOperationException("A selected candidate no longer has a passing replay.");
            try
            {
                patches.Add(JsonSerializer.Deserialize<SparkyReviewPatch>(candidate.PatchJson, CandidateJsonOptions)
                    ?? throw new JsonException());
                expectationsByCandidate.Add(JsonSerializer.Deserialize<SparkyReviewCandidateExpectations>(candidate.ExpectationsJson, CandidateJsonOptions)
                    ?? throw new JsonException());
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("A selected candidate has invalid saved patch or expectation data.");
            }
        }

        if (HasPatchConflicts(patches))
            throw new InvalidOperationException("Selected candidate patches conflict on the same configuration field.");
        if (!TryMergeCandidateExpectations(expectationsByCandidate, out IReadOnlyList<SparkyReviewTraceExpectation> affectedCases,
                out IReadOnlyList<Guid> goldenIds, out IReadOnlyDictionary<Guid, bool> goldenChecklistPassed))
            throw new InvalidOperationException("Selected candidate expectations conflict; apply a non-conflicting selection or edit and replay a candidate.");

        SparkyProfileSnapshot working = target;
        var appliedFingerprints = new HashSet<string>(StringComparer.Ordinal);
        foreach (SparkyReviewPatch patch in patches)
        {
            string fingerprint = JsonSerializer.Serialize<SparkyReviewPatch>(patch, CandidateJsonOptions);
            if (!appliedFingerprints.Add(fingerprint))
                continue;
            if (!SparkyTraceReviewValidator.TryApplyPatch(patch, working, out SparkyProfileDraft? configuration, out IReadOnlyList<string> errors))
                throw new InvalidOperationException("A selected candidate no longer validates: " + string.Join(" ", errors));
            working = working with { RevisionId = "review-merge-preview", Configuration = configuration! };
        }

        IReadOnlyList<SparkyEvaluationExample> availableGolden = goldenIds.Count == 0
            ? []
            : await _store.GetEvaluationExamplesAsync(SparkyApiProfile.Dev, SparkyReplayService.MaximumExamples, cancellationToken).ConfigureAwait(false);
        var goldenById = availableGolden.Where(example => example.IsGolden).ToDictionary(example => example.ExampleId);
        if (goldenIds.Any(id => !goldenById.ContainsKey(id)))
            throw new InvalidOperationException("A selected golden case is no longer current.");
        var combinedCases = new List<SparkyReviewReplayCase>(affectedCases.Count + goldenIds.Count);
        combinedCases.AddRange(affectedCases.Select(affected => new SparkyReviewReplayCase(
            affected.TraceRequestId, affected.Turns, IsGolden: false, affected.ChecklistPassed)));
        combinedCases.AddRange(goldenIds.Select(id => new SparkyReviewReplayCase(
            id, ResolveEvaluationTurns(goldenById[id]), IsGolden: true,
            goldenChecklistPassed.TryGetValue(id, out bool passed) ? passed : null)));

        SparkyReplayRun combinedReplay = await _replayService.RunCandidateAsync(
            run.TargetDevRevisionId!, "review-merge-" + Guid.NewGuid().ToString("N"), working.Configuration,
            combinedCases, liveKnowledgeFixtureId: null, cancellationToken).ConfigureAwait(false);
        var combinedCounts = CountAssertions(combinedReplay);
        SparkyReviewCandidateStatus combinedStatus = combinedCounts.Failed > 0
            ? SparkyReviewCandidateStatus.Regression
            : combinedCounts.Pending > 0
                ? SparkyReviewCandidateStatus.NeedsExpectations
                : SparkyReviewCandidateStatus.Validated;

        if (combinedStatus != SparkyReviewCandidateStatus.Validated)
        {
            foreach (SparkyReviewCandidate candidate in candidates)
                await _store.SaveReviewCandidateAsync(candidate with
                {
                    Status = combinedStatus,
                    ReplayId = combinedReplay.ReplayId,
                    OperatorDecision = "combined_replay",
                    OperatorReason = "The combined selected changes did not pass the replay gate.",
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                }, cancellationToken).ConfigureAwait(false);
            return new SparkyReviewCandidateApplyResult(
                null, combinedReplay.ReplayId, request.CandidateIds, run.TargetDevRevisionId!, combinedStatus,
                combinedCounts.Failed, combinedCounts.Pending);
        }

        SparkyProfileOperationResult saved = await _profileManager.SaveReviewedDevCandidateAsync(
            SparkyApiProfile.Dev,
            run.TargetDevRevisionId!,
            working.Configuration,
            $"Trace review {runId:N}: {request.Reason.Trim()}",
            cancellationToken).ConfigureAwait(false);
        if (!saved.Success || saved.RevisionId is null)
        {
            if (saved.ErrorCode == "dev_target_changed")
                throw new InvalidOperationException("The Dev target changed during the combined replay; no draft was saved.");
            throw new InvalidOperationException(saved.ErrorCode ?? "The reviewed Dev draft could not be saved.");
        }

        foreach (SparkyReviewCandidate candidate in candidates)
            await _store.SaveReviewCandidateAsync(candidate with
            {
                ReplayId = combinedReplay.ReplayId,
                OperatorDecision = "applied",
                OperatorReason = $"Saved as Dev draft {saved.RevisionId}.",
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }, cancellationToken).ConfigureAwait(false);

        return new SparkyReviewCandidateApplyResult(
            saved.RevisionId, combinedReplay.ReplayId, request.CandidateIds, run.TargetDevRevisionId!,
            SparkyReviewCandidateStatus.Validated, combinedCounts.Failed, combinedCounts.Pending);
    }

    internal static bool HasPatchConflicts(IReadOnlyList<SparkyReviewPatch> patches)
    {
        var valuesByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SparkyReviewPatch patch in patches)
        {
            foreach ((string key, string value) in GetPatchValues(patch))
            {
                if (valuesByKey.TryGetValue(key, out string? prior) && !string.Equals(prior, value, StringComparison.Ordinal))
                    return true;
                valuesByKey[key] = value;
            }
        }
        return false;
    }

    private static IEnumerable<(string Key, string Value)> GetPatchValues(SparkyReviewPatch patch)
    {
        switch (patch)
        {
            case SparkyRouteAliasPatch route:
                yield return ($"route:{route.Alias.LanguageId}:{SparkyProfileValidator.NormalizePhrase(route.Alias.Phrase)}",
                    $"{route.Alias.Intent}:{route.Alias.Priority}:{string.Join(',', route.Alias.ExcludedPhrases ?? [])}");
                break;
            case SparkyEntityAliasPatch entity:
                yield return ($"entity:{entity.EntityKind}:{entity.LanguageId}:{SparkyProfileValidator.NormalizePhrase(entity.Phrase)}",
                    entity.CanonicalDefinitionName);
                break;
            case SparkyRetrievalSettingsPatch retrieval:
                yield return ("retrieval", JsonSerializer.Serialize(retrieval.Settings, CandidateJsonOptions));
                break;
            case SparkyAnswerGenerationSettingsPatch answer:
                if (answer.Temperature is { } temperature)
                    yield return ("answer.temperature", temperature.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                if (answer.TopP is { } topP)
                    yield return ("answer.topP", topP.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                break;
        }
    }

    private static bool HasCurrentCandidateProvenance(
        SparkyReviewCandidate candidate,
        SparkyReviewRun run,
        SparkyReviewGroup group,
        SparkyProfileSnapshot target)
    {
        SparkyReviewCandidateProvenance? provenance;
        try
        {
            provenance = JsonSerializer.Deserialize<SparkyReviewCandidateProvenance>(candidate.ProvenanceJson, CandidateJsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        return provenance is not null &&
               provenance.SourceProfile == run.Profile &&
               string.Equals(provenance.SourceRevisionId, group.SourceVersionsCaptured ? group.SourceRevisionId : run.SourceRevisionId, StringComparison.Ordinal) &&
               string.Equals(provenance.SourceBundleVersion, group.SourceVersionsCaptured ? group.SourceBundleVersion : run.SourceBundleVersion, StringComparison.Ordinal) &&
               string.Equals(provenance.TargetDevRevisionId, run.TargetDevRevisionId, StringComparison.Ordinal) &&
               string.Equals(provenance.TargetDevBundleVersion, run.TargetDevBundleVersion, StringComparison.Ordinal) &&
               string.Equals(provenance.TargetDevRevisionId, target.RevisionId, StringComparison.Ordinal) &&
               string.Equals(provenance.TargetDevBundleVersion, target.BundleVersion, StringComparison.Ordinal);
    }

    private static bool TryMergeCandidateExpectations(
        IReadOnlyList<SparkyReviewCandidateExpectations> expectationSets,
        out IReadOnlyList<SparkyReviewTraceExpectation> affectedCases,
        out IReadOnlyList<Guid> goldenIds,
        out IReadOnlyDictionary<Guid, bool> goldenChecklistPassed)
    {
        var affected = new Dictionary<Guid, SparkyReviewTraceExpectation>();
        var goldenVerdicts = new Dictionary<Guid, bool>();
        var golden = new HashSet<Guid>();
        foreach (SparkyReviewCandidateExpectations expectationSet in expectationSets)
        {
            foreach (SparkyReviewTraceExpectation value in expectationSet.AffectedCases)
            {
                if (affected.TryGetValue(value.TraceRequestId, out SparkyReviewTraceExpectation? existing))
                {
                    if (!string.Equals(JsonSerializer.Serialize(existing.Turns, CandidateJsonOptions),
                            JsonSerializer.Serialize(value.Turns, CandidateJsonOptions), StringComparison.Ordinal) ||
                        existing.ChecklistPassed != value.ChecklistPassed)
                    {
                        affectedCases = [];
                        goldenIds = [];
                        goldenChecklistPassed = new Dictionary<Guid, bool>();
                        return false;
                    }
                }
                else
                {
                    affected.Add(value.TraceRequestId, value);
                }
            }
            foreach (Guid id in expectationSet.GoldenExampleIds)
                golden.Add(id);
            foreach ((Guid id, bool passed) in expectationSet.GoldenChecklistPassed ?? new Dictionary<Guid, bool>())
            {
                if (goldenVerdicts.TryGetValue(id, out bool prior) && prior != passed)
                {
                    affectedCases = [];
                    goldenIds = [];
                    goldenChecklistPassed = new Dictionary<Guid, bool>();
                    return false;
                }
                goldenVerdicts[id] = passed;
            }
        }
        affectedCases = affected.Values.ToArray();
        goldenIds = golden.ToArray();
        goldenChecklistPassed = goldenVerdicts;
        return true;
    }

    private async Task<SparkyReviewCandidate> RequireCandidateAsync(
        Guid runId,
        Guid groupId,
        Guid candidateId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken)
    {
        if (candidateId == Guid.Empty)
            throw new ArgumentException("A valid candidate ID is required.", nameof(candidateId));
        IReadOnlyList<SparkyReviewCandidate> candidates = await GetCandidatesAsync(runId, groupId, profile, cancellationToken).ConfigureAwait(false);
        return candidates.SingleOrDefault(candidate => candidate.CandidateId == candidateId)
            ?? throw new KeyNotFoundException("The review candidate does not exist.");
    }

    private static void ValidateOperatorReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1_000 || reason.Any(char.IsControl))
            throw new ArgumentException("A plain-text operator reason of 1–1000 characters is required.", nameof(reason));
    }

    internal async Task<SparkyReviewAnalyzerInput> BuildAnalyzerInputAsync(
        SparkyReviewRun run,
        SparkyReviewGroup group,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<SparkyTraceTimeline> timelines = await LoadTimelinesAsync(run.Profile, group.TraceRequestIds, cancellationToken).ConfigureAwait(false);
        return BuildAnalyzerInput(run, group, timelines);
    }

    internal Task SaveGroupAsync(SparkyReviewGroup group, CancellationToken cancellationToken) =>
        _store.SaveReviewGroupAsync(group, cancellationToken);

    internal Task DeleteCandidatesAsync(SparkyReviewGroup group, CancellationToken cancellationToken) =>
        _store.DeleteReviewCandidatesAsync(group.RunId, group.GroupId, group.Profile, cancellationToken);

    internal Task UpdateRunAsync(SparkyReviewRunUpdate update, CancellationToken cancellationToken) =>
        _store.UpdateReviewRunAsync(update, cancellationToken);

    internal Task<SparkyReviewRun?> LoadRunAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken) =>
        _store.GetReviewRunAsync(runId, profile, cancellationToken);

    internal Task<IReadOnlyList<SparkyReviewGroup>> LoadGroupsAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken) =>
        _store.GetReviewGroupsAsync(runId, profile, cancellationToken);

    private async Task<IReadOnlyList<SparkyTraceTimeline>> LoadTimelinesAsync(
        SparkyApiProfile profile,
        IReadOnlyList<Guid> requestIds,
        CancellationToken cancellationToken)
    {
        var result = new List<SparkyTraceTimeline>(requestIds.Count);
        foreach (Guid requestId in requestIds)
        {
            SparkyTraceTimeline? timeline = await _store.GetTraceAsync(requestId, profile, cancellationToken).ConfigureAwait(false);
            if (timeline is null)
                throw new KeyNotFoundException("A selected trace no longer exists.");
            result.Add(timeline);
        }
        return result;
    }

    private static IReadOnlyList<SparkyReviewTraceDiagnostic> BuildDiagnostics(IReadOnlyList<SparkyTraceTimeline> timelines) =>
        timelines.Select(timeline =>
        {
            SparkyTraceEvent[] events = timeline.Events.Where(traceEvent => traceEvent.Source == "AI")
                .OrderBy(traceEvent => traceEvent.RecordedAtUtc).ThenBy(traceEvent => traceEvent.EventId).ToArray();
            SparkyTraceEvent? latest = events.LastOrDefault();
            bool contentAvailable = events.Any(traceEvent => traceEvent.Question is not null || traceEvent.Answer is not null ||
                traceEvent.SearchQuery is not null || traceEvent.SelectedEvidence is { Count: > 0 });
            return new SparkyReviewTraceDiagnostic(timeline.RequestId, timeline.Environment,
                latest?.ConfigRevision, latest?.BundleVersion,
                latest?.RouteDecision is { } route ? route with { MatchedAliasPhrase = null } : null,
                latest?.EffectiveIntent, latest?.EffectiveFocus, latest?.ResolverCategory ?? latest?.ResolverDiagnostics?.EntityKind,
                latest?.ResolverOutcome ?? latest?.ResolverDiagnostics?.OutcomeCode,
                events.SelectMany(traceEvent => traceEvent.SelectedSourceIds ?? []).Distinct(StringComparer.Ordinal).ToArray(),
                contentAvailable);
        }).ToArray();

    private async Task<SparkyReviewRun> RequireRunAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken) =>
        await _store.GetReviewRunAsync(runId, profile, cancellationToken).ConfigureAwait(false)
        ?? throw new KeyNotFoundException("The review run does not exist.");

    private static void ValidateStartRequest(SparkyTraceReviewStartRequest request)
    {
        if (request is null || request.Filter is null || request.Filter.Profile is not (SparkyApiProfile.Dev or SparkyApiProfile.Live) ||
            request.SelectedTraceRequestIds is null || request.SelectedTraceRequestIds.Count is < 1 or > SparkyTraceReviewLimits.MaximumTracesPerRun ||
            request.SelectedTraceRequestIds.Any(id => id == Guid.Empty) ||
            request.SelectedTraceRequestIds.Distinct().Count() != request.SelectedTraceRequestIds.Count ||
            request.SelectedTraceRequestIds.Count > request.Filter.MaximumTraceCount)
            throw new ArgumentException("The review start request is invalid.", nameof(request));
    }

    private static string? GetSingleValue(IEnumerable<string?> values)
    {
        string[] distinct = values.OfType<string>().Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return distinct.Length == 1 ? distinct[0] : null;
    }

    private static JsonSerializerOptions CreateDiagnosisJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static JsonSerializerOptions CreateCandidateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static IReadOnlyList<SparkyReviewGroup> GroupDiagnostics(
        Guid runId,
        IReadOnlyList<SparkyReviewTraceDiagnostic> traces,
        DateTimeOffset createdAtUtc)
    {
        if (runId == Guid.Empty || traces is null || traces.Count is < 1 or > SparkyTraceReviewLimits.MaximumTracesPerRun)
            throw new ArgumentException("A run ID and bounded trace list are required.");

        createdAtUtc = createdAtUtc.ToUniversalTime();
        var grouped = new Dictionary<string, List<SparkyReviewTraceDiagnostic>>(StringComparer.Ordinal);
        foreach (SparkyReviewTraceDiagnostic trace in traces)
        {
            if (trace.RequestId == Guid.Empty || trace.Profile is not (SparkyApiProfile.Dev or SparkyApiProfile.Live))
                throw new ArgumentException("A trace diagnostic has an invalid ID or profile.", nameof(traces));
            string signature = CreateDiagnosticSignature(trace);
            if (!grouped.TryGetValue(signature, out List<SparkyReviewTraceDiagnostic>? group))
            {
                group = [];
                grouped.Add(signature, group);
            }
            group.Add(trace);
        }

        return grouped
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair =>
            {
                SparkyReviewTraceDiagnostic first = pair.Value[0];
                Guid groupId = CreateStableGroupId(runId, pair.Key);
                Guid[] traceIds = pair.Value.Select(trace => trace.RequestId).OrderBy(id => id).ToArray();
                string status = first.ContentAvailable ? "Pending" : "MetadataOnly";
                return new SparkyReviewGroup(groupId, runId, first.Profile, pair.Key, status, traceIds,
                    DiagnosisJson: null, Attempt: 1, createdAtUtc, createdAtUtc,
                    SourceRevisionId: first.SourceRevisionId, SourceBundleVersion: first.SourceBundleVersion,
                    SourceVersionsCaptured: true);
            })
            .ToArray();
    }

    internal static SparkyReviewAnalyzerInput BuildAnalyzerInput(
        SparkyReviewRun run,
        SparkyReviewGroup group,
        IReadOnlyList<SparkyTraceTimeline> timelines)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(timelines);
        if (run.RunId != group.RunId || run.Profile != group.Profile || group.TraceRequestIds.Count is < 1 or > SparkyTraceReviewLimits.MaximumTracesPerRun)
            throw new ArgumentException("The review run and diagnostic group do not match.");

        var timelineById = timelines.ToDictionary(timeline => timeline.RequestId);
        if (timelineById.Count != group.TraceRequestIds.Count || group.TraceRequestIds.Any(id => !timelineById.ContainsKey(id)))
            throw new ArgumentException("The diagnostic group is missing one or more selected traces.", nameof(timelines));

        var evidence = new List<SparkyReviewTraceEvidence>(group.TraceRequestIds.Count);
        int label = 1;
        foreach (Guid requestId in group.TraceRequestIds.Order())
        {
            SparkyTraceEvent[] events = timelineById[requestId].Events
                .Where(traceEvent => string.Equals(traceEvent.Source, "AI", StringComparison.OrdinalIgnoreCase))
                .OrderBy(traceEvent => traceEvent.RecordedAtUtc)
                .ThenBy(traceEvent => traceEvent.EventId)
                .ToArray();
            SparkyTraceEvent? latest = events.LastOrDefault();
            SparkyTraceEvent? questionEvent = events.LastOrDefault(traceEvent => traceEvent.Question is not null);
            SparkyTraceEvent? answerEvent = events.LastOrDefault(traceEvent => traceEvent.Answer is not null);
            SparkyTraceEvent? routeEvent = events.LastOrDefault(traceEvent => traceEvent.RouteDecision is not null);
            string[] sourceIds = events.SelectMany(traceEvent => traceEvent.SelectedSourceIds ?? [])
                .Where(sourceId => !string.IsNullOrWhiteSpace(sourceId))
                .Distinct(StringComparer.Ordinal)
                .Take(20)
                .ToArray();
            SparkyReviewSelectedEvidence[] selectedEvidence = events
                .SelectMany(traceEvent => traceEvent.SelectedEvidence ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item.SourceId) && !string.IsNullOrWhiteSpace(item.Text))
                .GroupBy(item => item.SourceId, StringComparer.Ordinal)
                .Select(items => items.Last())
                .Take(MaximumSelectedEvidence)
                .Select(item => new SparkyReviewSelectedEvidence(
                    item.SourceId,
                    item.Text.Length <= MaximumEvidenceCharacters ? item.Text : item.Text[..MaximumEvidenceCharacters]))
                .ToArray();

            bool contentAvailable = questionEvent?.Question is not null || answerEvent?.Answer is not null ||
                                    latest?.SearchQuery is not null || selectedEvidence.Length > 0;
            evidence.Add(new SparkyReviewTraceEvidence(
                $"T{label++}",
                contentAvailable,
                contentAvailable ? questionEvent?.Question : null,
                contentAvailable ? answerEvent?.Answer : null,
                latest?.RouteDecision?.DecisionSource ?? routeEvent?.RouteDecision?.DecisionSource,
                latest?.RouteDecision?.ReasonCode ?? routeEvent?.RouteDecision?.ReasonCode,
                latest?.EffectiveIntent,
                latest?.EffectiveFocus,
                latest?.SearchQuery,
                latest?.ResolverCategory ?? latest?.ResolverDiagnostics?.EntityKind,
                latest?.ResolverOutcome ?? latest?.ResolverDiagnostics?.OutcomeCode,
                sourceIds,
                contentAvailable ? selectedEvidence : []));
        }

        return new SparkyReviewAnalyzerInput(
            run.Profile,
            group.SourceVersionsCaptured ? group.SourceRevisionId : run.SourceRevisionId,
            group.SourceVersionsCaptured ? group.SourceBundleVersion : run.SourceBundleVersion,
            run.TargetDevRevisionId,
            run.TargetDevBundleVersion,
            evidence);
    }

    internal static IReadOnlyList<SparkyReviewGroup> BuildMembershipGroups(
        Guid runId,
        IReadOnlyList<SparkyReviewTraceDiagnostic> traces,
        IReadOnlyList<IReadOnlyList<Guid>> memberships,
        DateTimeOffset createdAtUtc)
    {
        if (runId == Guid.Empty || traces is null || traces.Count is < 1 or > SparkyTraceReviewLimits.MaximumTracesPerRun ||
            memberships is null || memberships.Count is < 1 or > SparkyTraceReviewLimits.MaximumTracesPerRun)
            throw new ArgumentException("A bounded run and exact trace membership partition are required.");

        var diagnostics = traces.ToDictionary(trace => trace.RequestId);
        var assigned = new HashSet<Guid>();
        foreach (IReadOnlyList<Guid>? membership in memberships)
        {
            if (membership is null || membership.Count == 0)
                throw new ArgumentException("Membership groups must not be empty.", nameof(memberships));
            foreach (Guid requestId in membership)
            {
                if (!diagnostics.ContainsKey(requestId) || !assigned.Add(requestId))
                    throw new ArgumentException("Membership groups must contain each selected trace exactly once.", nameof(memberships));
            }
        }
        if (assigned.Count != diagnostics.Count)
            throw new ArgumentException("Membership groups must contain each selected trace exactly once.", nameof(memberships));

        createdAtUtc = createdAtUtc.ToUniversalTime();
        return memberships.Select(membership =>
        {
            SparkyReviewTraceDiagnostic[] members = membership.Select(id => diagnostics[id]).OrderBy(trace => trace.RequestId).ToArray();
            if (members.Select(trace => trace.Profile).Distinct().Count() != 1)
                throw new ArgumentException("A manual group cannot combine different profiles.", nameof(memberships));
            if (members.Select(trace => (trace.SourceRevisionId, trace.SourceBundleVersion)).Distinct().Count() != 1)
                throw new ArgumentException("A manual group cannot combine traces from different source revisions or bundles.", nameof(memberships));
            string[] signatures = members.Select(trace => $"{trace.RequestId:D}:{CreateDiagnosticSignature(trace)}")
                .Order(StringComparer.Ordinal).ToArray();
            string signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", signatures))));
            bool contentAvailable = members.Any(trace => trace.ContentAvailable);
            return new SparkyReviewGroup(
                CreateStableGroupId(runId, signature), runId, members[0].Profile, signature,
                contentAvailable ? "Pending" : "MetadataOnly", members.Select(trace => trace.RequestId).ToArray(),
                DiagnosisJson: null, Attempt: 1, createdAtUtc, createdAtUtc,
                SourceRevisionId: members[0].SourceRevisionId, SourceBundleVersion: members[0].SourceBundleVersion,
                SourceVersionsCaptured: true);
        }).ToArray();
    }

    private static string CreateDiagnosticSignature(SparkyReviewTraceDiagnostic trace)
    {
        string[] sourceIds = (trace.SelectedSourceIds ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var signature = new DiagnosticSignature(
            trace.Profile,
            trace.SourceRevisionId ?? string.Empty,
            trace.SourceBundleVersion ?? string.Empty,
            trace.ContentAvailable,
            Normalize(trace.RouteDecision?.DecisionSource),
            Normalize(trace.RouteDecision?.ReasonCode),
            Normalize(trace.EffectiveIntent),
            Normalize(trace.EffectiveFocus),
            Normalize(trace.ResolverCategory),
            Normalize(trace.ResolverOutcome),
            sourceIds);
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(signature)));
        return Convert.ToHexString(bytes);
    }

    private static Guid CreateStableGroupId(Guid runId, string signature)
    {
        byte[] runIdBytes = runId.ToByteArray();
        byte[] signatureBytes = Encoding.ASCII.GetBytes(signature);
        byte[] source = new byte[runIdBytes.Length + signatureBytes.Length];
        Buffer.BlockCopy(runIdBytes, 0, source, 0, runIdBytes.Length);
        Buffer.BlockCopy(signatureBytes, 0, source, runIdBytes.Length, signatureBytes.Length);
        return new Guid(SHA256.HashData(source)[..16]);
    }

    private static string Normalize(string? value) => value?.Trim().ToLowerInvariant() ?? string.Empty;

    private sealed record DiagnosticSignature(
        SparkyApiProfile Profile,
        string SourceRevisionId,
        string SourceBundleVersion,
        bool ContentAvailable,
        string DecisionSource,
        string DecisionReason,
        string EffectiveIntent,
        string EffectiveFocus,
        string ResolverCategory,
        string ResolverOutcome,
        IReadOnlyList<string> SelectedSourceIds);
}
