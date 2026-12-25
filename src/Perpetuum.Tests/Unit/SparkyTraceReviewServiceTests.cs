using Perpetuum.ItemStatsExporter;
using System.Text.Json;
using Perpetuum.Services.Sparky;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceReviewServiceTests
{
    [Fact]
    public void Deterministic_groups_merge_matching_decisions_and_isolate_versions_and_metadata_only_traces()
    {
        Guid runId = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-10-17T12:00:00Z");
        var sameA = new SparkyReviewTraceDiagnostic(
            Guid.NewGuid(), SparkyApiProfile.Dev, "dev-rev-1", "bundle-a",
            new SparkyRouteDecisionDiagnostics("alias", "literal_alias_match", "Theseus"),
            "MechanicsLore", "Question", "lore", "not_found", ["lore-archer"], ContentAvailable: true);
        var sameB = sameA with { RequestId = Guid.NewGuid() };
        var otherBundle = sameA with { RequestId = Guid.NewGuid(), SourceBundleVersion = "bundle-b" };
        var metadataOnly = sameA with { RequestId = Guid.NewGuid(), ContentAvailable = false };

        IReadOnlyList<SparkyReviewGroup> groups = SparkyTraceReviewService.GroupDiagnostics(
            runId, [sameA, sameB, otherBundle, metadataOnly], now);

        Assert.Equal(3, groups.Count);
        var matchingGroup = Assert.Single(groups, group => group.TraceRequestIds.Count == 2);
        Assert.Equal(new[] { sameA.RequestId, sameB.RequestId }.Order(), matchingGroup.TraceRequestIds.Order());
        Assert.Equal("Pending", matchingGroup.Status);
        Assert.Contains(groups, group => group.TraceRequestIds.Contains(otherBundle.RequestId));
        var metadataGroup = Assert.Single(groups, group => group.TraceRequestIds.Contains(metadataOnly.RequestId));
        Assert.Equal("MetadataOnly", metadataGroup.Status);
        Assert.NotEqual(matchingGroup.Signature, metadataGroup.Signature);
    }

    [Fact]
    public void Deterministic_group_ids_and_signatures_do_not_depend_on_input_order()
    {
        Guid runId = Guid.NewGuid();
        var traceA = new SparkyReviewTraceDiagnostic(
            Guid.NewGuid(), SparkyApiProfile.Live, "live-rev-7", "bundle-live",
            null, "StructuredRobot", "CompareStats", "robot_stats", "not_found", ["robot:kain"], ContentAvailable: true);
        var traceB = traceA with { RequestId = Guid.NewGuid() };

        IReadOnlyList<SparkyReviewGroup> forward = SparkyTraceReviewService.GroupDiagnostics(runId, [traceA, traceB], DateTimeOffset.UtcNow);
        IReadOnlyList<SparkyReviewGroup> reverse = SparkyTraceReviewService.GroupDiagnostics(runId, [traceB, traceA], DateTimeOffset.UtcNow);

        var forwardGroup = Assert.Single(forward);
        var reverseGroup = Assert.Single(reverse);
        Assert.Equal(forwardGroup.GroupId, reverseGroup.GroupId);
        Assert.Equal(forwardGroup.Signature, reverseGroup.Signature);
        Assert.Equal(forwardGroup.TraceRequestIds.Order(), reverseGroup.TraceRequestIds.Order());
    }

    [Fact]
    public void Analyzer_input_uses_operator_labels_and_cited_evidence_without_request_ids()
    {
        Guid requestId = Guid.NewGuid();
        Guid runId = Guid.NewGuid();
        var trace = new SparkyTraceTimeline(requestId, SparkyApiProfile.Dev,
        [
            new Perpetuum.ItemStatsExporter.SparkyTraceEvent(Guid.NewGuid(), requestId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
                SearchQuery: "Who is Theseus?", SelectedSourceIds: ["lore-archer"],
                Question: "Who is Theseus?", Answer: "The recorded answer.",
                EffectiveIntent: "MechanicsLore", EffectiveFocus: "Question", ResolverCategory: "lore",
                ResolverOutcome: "not_found", SelectedEvidence: [new("lore-archer", 0, "curated", "Archer evidence")],
                RouteDecision: new("alias", "literal_alias_match", "secret alias text"))
        ]);
        var run = new SparkyReviewRun(runId, SparkyApiProfile.Dev, SparkyReviewRunStatus.Running,
            new SparkyTraceReviewFilter(SparkyApiProfile.Dev), [requestId], "dev-r1", "bundle-a", "dev-r2", "bundle-b",
            0, 1, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var group = new SparkyReviewGroup(Guid.NewGuid(), runId, SparkyApiProfile.Dev, "signature", "Pending",
            [requestId], null, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        SparkyReviewAnalyzerInput input = SparkyTraceReviewService.BuildAnalyzerInput(run, group, [trace]);
        string serialized = JsonSerializer.Serialize(input, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.DoesNotContain(requestId.ToString("D"), serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret alias text", serialized, StringComparison.Ordinal);
        Assert.Contains("T1", serialized, StringComparison.Ordinal);
        Assert.Contains("Archer evidence", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void Manual_membership_can_split_matching_diagnostics_and_merge_different_diagnostics()
    {
        Guid runId = Guid.NewGuid();
        var first = new SparkyReviewTraceDiagnostic(Guid.NewGuid(), SparkyApiProfile.Dev, "r1", "b1", null,
            "MechanicsLore", "Question", "lore", "not_found", ["lore-a"], true);
        var second = first with { RequestId = Guid.NewGuid() };
        var third = first with { RequestId = Guid.NewGuid(), EffectiveFocus = "Comparison" };

        IReadOnlyList<SparkyReviewGroup> groups = SparkyTraceReviewService.BuildMembershipGroups(
            runId, [first, second, third], [[first.RequestId], [second.RequestId, third.RequestId]], DateTimeOffset.UtcNow);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, group => group.TraceRequestIds.SequenceEqual([first.RequestId]));
        Assert.Contains(groups, group => group.TraceRequestIds.Order().SequenceEqual(new[] { second.RequestId, third.RequestId }.Order()));
        Assert.NotEqual(groups[0].GroupId, groups[1].GroupId);
    }

    [Fact]
    public void Manual_membership_requires_an_exact_partition_of_selected_traces()
    {
        Guid runId = Guid.NewGuid();
        var first = new SparkyReviewTraceDiagnostic(Guid.NewGuid(), SparkyApiProfile.Dev, "r1", "b1", null,
            "MechanicsLore", "Question", "lore", "not_found", ["lore-a"], true);
        var second = first with { RequestId = Guid.NewGuid() };

        Assert.Throws<ArgumentException>(() => SparkyTraceReviewService.BuildMembershipGroups(
            runId, [first, second], [[first.RequestId], [first.RequestId]], DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => SparkyTraceReviewService.BuildMembershipGroups(
            runId, [first, second], [[first.RequestId]], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Manual_membership_cannot_merge_traces_from_different_source_versions()
    {
        Guid runId = Guid.NewGuid();
        var first = new SparkyReviewTraceDiagnostic(Guid.NewGuid(), SparkyApiProfile.Live, "live-r1", "bundle-a", null,
            "MechanicsLore", "Question", "lore", "not_found", ["lore-a"], true);
        var second = first with { RequestId = Guid.NewGuid(), SourceRevisionId = "live-r2", SourceBundleVersion = "bundle-b" };

        Assert.Throws<ArgumentException>(() => SparkyTraceReviewService.BuildMembershipGroups(
            runId, [first, second], [[first.RequestId, second.RequestId]], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Analyzer_input_uses_group_source_versions_when_run_contains_multiple_versions()
    {
        Guid runId = Guid.NewGuid();
        Guid requestId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var diagnostic = new SparkyReviewTraceDiagnostic(requestId, SparkyApiProfile.Live, "live-r2", "bundle-b", null,
            "MechanicsLore", "Question", "lore", "not_found", ["lore-a"], true);
        SparkyReviewGroup group = Assert.Single(SparkyTraceReviewService.GroupDiagnostics(runId, [diagnostic], now));
        var run = new SparkyReviewRun(runId, SparkyApiProfile.Live, SparkyReviewRunStatus.Running,
            new SparkyTraceReviewFilter(SparkyApiProfile.Live), [requestId], null, null, "dev-r1", "dev-bundle",
            0, 1, null, false, now, now);
        var timeline = new SparkyTraceTimeline(requestId, SparkyApiProfile.Live,
            [new Perpetuum.ItemStatsExporter.SparkyTraceEvent(Guid.NewGuid(), requestId, "AI", "answer", "answered", now,
                ConfigRevision: "live-r2", BundleVersion: "bundle-b", Question: "Who is Nia?", Answer: "Recorded answer.")]);

        SparkyReviewAnalyzerInput input = SparkyTraceReviewService.BuildAnalyzerInput(run, group, [timeline]);

        Assert.Equal("live-r2", group.SourceRevisionId);
        Assert.Equal("bundle-b", group.SourceBundleVersion);
        Assert.Equal("live-r2", input.SourceRevisionId);
        Assert.Equal("bundle-b", input.SourceBundleVersion);
    }

    [Fact]
    public async Task Start_persists_selected_traces_and_deterministic_groups_together()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "trace-review.db"));
        var first = Trace("who is Theseus?");
        var second = Trace("who is Theseus?");
        await store.AppendAsync(first, SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        await store.AppendAsync(second, SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        var service = new SparkyTraceReviewService(store, _ => CreateSnapshot());

        SparkyReviewRunDetails details = await service.StartAsync(
            new SparkyTraceReviewStartRequest(
                new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 20),
                [first.RequestId, second.RequestId]),
            TestContext.Current.CancellationToken);

        SparkyReviewRun persisted = Assert.IsType<SparkyReviewRun>(await store.GetReviewRunAsync(
            details.Run.RunId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));
        SparkyReviewGroup group = Assert.Single(await store.GetReviewGroupsAsync(
            details.Run.RunId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));
        Assert.Equal(SparkyReviewRunStatus.Queued, persisted.Status);
        Assert.Equal(1, persisted.TotalGroupCount);
        Assert.Equal(2, group.TraceRequestIds.Count);
        foreach (Guid requestId in details.Run.SelectedTraceRequestIds)
            Assert.Equal(SparkyReviewStatus.InReview,
                await store.GetTraceReviewStatusAsync(requestId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Start_allows_diagnosis_only_when_no_dev_target_exists()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "trace-review-no-dev.db"));
        var trace = Trace("Who is Theseus?");
        await store.AppendAsync(trace, SparkyApiProfile.Live, captureContent: true, TestContext.Current.CancellationToken);
        var service = new SparkyTraceReviewService(store, _ => null);

        SparkyReviewRunDetails details = await service.StartAsync(
            new SparkyTraceReviewStartRequest(
                new SparkyTraceReviewFilter(SparkyApiProfile.Live, MaximumTraceCount: 20), [trace.RequestId]),
            TestContext.Current.CancellationToken);

        Assert.Null(details.Run.TargetDevRevisionId);
        Assert.Null(details.Run.TargetDevBundleVersion);
    }

    [Fact]
    public async Task Candidate_is_marked_stale_and_cannot_be_accepted_after_dev_target_changes()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "trace-review-stale.db"));
        var trace = Trace("Who is Theseus?");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        SparkyProfileSnapshot target = CreateSnapshot();
        var service = new SparkyTraceReviewService(store, _ => target, devTargetSnapshotProvider: () => target);
        SparkyReviewRunDetails runDetails = await service.StartAsync(
            new SparkyTraceReviewStartRequest(
                new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 20), [trace.RequestId]),
            TestContext.Current.CancellationToken);
        SparkyReviewGroup group = Assert.Single(runDetails.Groups);
        Guid candidateId = Guid.NewGuid();
        var candidate = new SparkyReviewCandidate(candidateId, runDetails.Run.RunId, group.GroupId, SparkyApiProfile.Dev,
            SparkyReviewCandidateStatus.Validated, "{}",
            JsonSerializer.Serialize(new SparkyReviewCandidateProvenance(SparkyApiProfile.Dev, runDetails.Run.SourceRevisionId,
                runDetails.Run.SourceBundleVersion, target.RevisionId, target.BundleVersion, SparkyReviewConfidence.High, [], "Test.")),
            "{}", "replayed", null, Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ExpectationsReviewed: true);
        await store.SaveReviewCandidateAsync(candidate, TestContext.Current.CancellationToken);
        target = target with { RevisionId = "target-dev-r2" };

        SparkyReviewCandidate listed = Assert.Single(await service.GetCandidatesAsync(
            runDetails.Run.RunId, group.GroupId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));

        Assert.Equal(SparkyReviewCandidateStatus.Stale, listed.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideCandidateAsync(
            runDetails.Run.RunId, group.GroupId, candidateId, SparkyApiProfile.Dev,
            new SparkyReviewCandidateDecisionRequest("accept", "Stale candidate."), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Accepted_but_unapplied_candidate_becomes_stale_when_dev_target_changes()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "trace-review-accepted-stale.db"));
        var trace = Trace("Who is Theseus?");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        SparkyProfileSnapshot target = CreateSnapshot();
        var service = new SparkyTraceReviewService(store, _ => target, devTargetSnapshotProvider: () => target);
        SparkyReviewRunDetails runDetails = await service.StartAsync(
            new SparkyTraceReviewStartRequest(
                new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 20), [trace.RequestId]),
            TestContext.Current.CancellationToken);
        SparkyReviewGroup group = Assert.Single(runDetails.Groups);
        Guid candidateId = Guid.NewGuid();
        var candidate = new SparkyReviewCandidate(candidateId, runDetails.Run.RunId, group.GroupId, SparkyApiProfile.Dev,
            SparkyReviewCandidateStatus.Accepted, "{}", "{}", "{}", "reviewed", "accept", null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ExpectationsReviewed: true);
        await store.SaveReviewCandidateAsync(candidate, TestContext.Current.CancellationToken);
        target = target with { RevisionId = "target-dev-r2" };

        SparkyReviewCandidate listed = Assert.Single(await service.GetCandidatesAsync(
            runDetails.Run.RunId, group.GroupId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));

        Assert.Equal(SparkyReviewCandidateStatus.Stale, listed.Status);
    }

    [Fact]
    public async Task Repeated_accept_does_not_mutate_an_already_accepted_candidate_after_dev_target_changes()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "trace-review-terminal-decision.db"));
        var trace = Trace("Who is Theseus?");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        SparkyProfileSnapshot target = CreateSnapshot();
        var service = new SparkyTraceReviewService(store, _ => target, devTargetSnapshotProvider: () => target);
        SparkyReviewRunDetails runDetails = await service.StartAsync(
            new SparkyTraceReviewStartRequest(
                new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 20), [trace.RequestId]),
            TestContext.Current.CancellationToken);
        SparkyReviewGroup group = Assert.Single(runDetails.Groups);
        Guid candidateId = Guid.NewGuid();
        var candidate = new SparkyReviewCandidate(candidateId, runDetails.Run.RunId, group.GroupId, SparkyApiProfile.Dev,
            SparkyReviewCandidateStatus.Accepted, "{}", "{}", "{}", "reviewed", "accept", null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ExpectationsReviewed: true);
        await store.SaveReviewCandidateAsync(candidate, TestContext.Current.CancellationToken);
        target = target with { RevisionId = "target-dev-r2" };

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideCandidateAsync(
            runDetails.Run.RunId, group.GroupId, candidateId, SparkyApiProfile.Dev,
            new SparkyReviewCandidateDecisionRequest("accept", "Repeated decision."), TestContext.Current.CancellationToken));

        SparkyReviewCandidate persisted = Assert.Single(await store.GetReviewCandidatesAsync(
            runDetails.Run.RunId, group.GroupId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));
        Assert.Equal(SparkyReviewCandidateStatus.Accepted, persisted.Status);
    }

    private static Perpetuum.ItemStatsExporter.SparkyTraceEvent Trace(string question)
    {
        Guid requestId = Guid.NewGuid();
        return new Perpetuum.ItemStatsExporter.SparkyTraceEvent(Guid.NewGuid(), requestId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
            SearchQuery: question, EffectiveIntent: "MechanicsLore", EffectiveFocus: "Question",
            ResolverCategory: "lore", ResolverOutcome: "not_found", SelectedSourceIds: ["lore-archer"],
            Question: question, Answer: "No local source found.");
    }

    private static SparkyProfileSnapshot CreateSnapshot()
    {
        const string version = "bundle-1234567890abcdef";
        var bundle = new SparkyKnowledgeBundle(SparkyKnowledgeBundle.CurrentSchemaVersion,
            new SparkyBundleManifest(version, "revision", DateTimeOffset.UtcNow,
                new Dictionary<int, string> { [0] = "english-hash" }, new Dictionary<string, string>()),
            [new SparkySupportedLanguage(0, "English", "english-hash", new Dictionary<string, string>())],
            [], [], [], new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));
        var configuration = SparkyProfileDraft.CreateDefault("test-model", version, 2000, 500, 30, 2, true, 30, 90);
        return new SparkyProfileSnapshot(SparkyApiProfile.Dev, "target-dev-r1", DateTimeOffset.UtcNow, configuration, bundle);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sparky-review-service-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
