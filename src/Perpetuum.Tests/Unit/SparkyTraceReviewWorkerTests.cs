using System.Net;
using Perpetuum.ItemStatsExporter;
using Perpetuum.Services.Sparky;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceReviewWorkerTests
{
    [Fact]
    public async Task Worker_persists_diagnosis_and_completes_a_queued_run()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "traces.db"));
        var trace = CreateTrace("T1 question", "not_found");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, true, TestContext.Current.CancellationToken);
        var service = new SparkyTraceReviewService(store, _ => CreateSnapshot());
        SparkyReviewRunDetails started = await service.StartAsync(CreateStartRequest([trace.RequestId]), TestContext.Current.CancellationToken);
        var analyzer = new DelegateAnalyzer((input, _) => Task.FromResult(new SparkyReviewAnalysisResult(
            new SparkyReviewDiagnosis(SparkyReviewDiagnosisCategory.NeedsSourceDataOrKnowledgeUpdate,
                "The selected source did not resolve the requested name.", SparkyReviewConfidence.High,
                [new SparkyReviewEvidenceReference("trace", "T1", "The resolver returned not_found.")],
                "Review the cited source."))));
        var worker = CreateWorker(store, service, analyzer);

        Assert.True(await worker.ProcessQueuedRunsOnceAsync(TestContext.Current.CancellationToken));

        SparkyReviewRunDetails? result = await service.GetRunAsync(started.Run.RunId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(SparkyReviewRunStatus.Completed, result.Run.Status);
        Assert.Equal(1, result.Run.CompletedGroupCount);
        var group = Assert.Single(result.Groups);
        Assert.Equal("Diagnosed", group.Status);
        Assert.Contains("NeedsSourceDataOrKnowledgeUpdate", group.DiagnosisJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Worker_persists_only_validated_typed_candidates_as_needing_operator_expectations()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "traces.db"));
        var trace = CreateTrace("my robot stats", "not_found");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, true, TestContext.Current.CancellationToken);
        var service = new SparkyTraceReviewService(store, _ => CreateSnapshot());
        SparkyReviewRunDetails started = await service.StartAsync(CreateStartRequest([trace.RequestId]), TestContext.Current.CancellationToken);
        var diagnosis = new SparkyReviewDiagnosis(SparkyReviewDiagnosisCategory.SupportedProfileCorrection,
            "The player used an unrecognized robot-stats phrase.", SparkyReviewConfidence.High,
            [new SparkyReviewEvidenceReference("trace", "T1", "The route was not recognized.")],
            "Review the proposed route alias.");
        var proposal = new SparkyReviewCandidateProposal(
            new SparkyRouteAliasPatch(new SparkyRouteAlias("my robot stats", SparkyIntent.StructuredRobot, 5, 0)),
            "Adds the wording used in T1.", SparkyReviewConfidence.High,
            [new SparkyReviewEvidenceReference("trace", "T1", "This phrase appeared in the question.")]);
        var analyzer = new DelegateAnalyzer((_, _) => Task.FromResult(new SparkyReviewAnalysisResult(diagnosis, [proposal])));

        await CreateWorker(store, service, analyzer).ProcessQueuedRunsOnceAsync(TestContext.Current.CancellationToken);

        var group = Assert.Single((await service.GetRunAsync(started.Run.RunId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken))!.Groups);
        SparkyReviewCandidate candidate = Assert.Single(await service.GetCandidatesAsync(started.Run.RunId, group.GroupId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken));
        Assert.Equal(SparkyReviewCandidateStatus.NeedsExpectations, candidate.Status);
        Assert.False(candidate.ExpectationsReviewed);
        Assert.Contains("route_alias", candidate.PatchJson, StringComparison.Ordinal);
        Assert.Contains("T1", candidate.ProvenanceJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Model_failure_interupts_run_and_preserves_groups_already_diagnosed()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "traces.db"));
        var first = CreateTrace("first", "not_found");
        var second = CreateTrace("second", "answered");
        await store.AppendBatchAsync([first, second], SparkyApiProfile.Dev, true, TestContext.Current.CancellationToken);
        var service = new SparkyTraceReviewService(store, _ => CreateSnapshot());
        SparkyReviewRunDetails started = await service.StartAsync(CreateStartRequest([first.RequestId, second.RequestId]), TestContext.Current.CancellationToken);
        var analyzer = new DelegateAnalyzer((input, call) => call == 1
            ? Task.FromResult(new SparkyReviewAnalysisResult(new SparkyReviewDiagnosis(
                SparkyReviewDiagnosisCategory.NeedsOperatorExpectation, "The route appears consistent.", SparkyReviewConfidence.Medium,
                [new SparkyReviewEvidenceReference("trace", "T1", "The recorded route was deterministic.")], "Confirm the expected behavior.")))
            : throw new HttpRequestException("local endpoint unavailable", null, HttpStatusCode.ServiceUnavailable));
        var worker = CreateWorker(store, service, analyzer);

        await worker.ProcessQueuedRunsOnceAsync(TestContext.Current.CancellationToken);

        SparkyReviewRunDetails? result = await service.GetRunAsync(started.Run.RunId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(SparkyReviewRunStatus.Interrupted, result.Run.Status);
        Assert.Equal("local_model_unavailable", result.Run.FailureCode);
        Assert.Equal(1, result.Run.CompletedGroupCount);
        Assert.Contains(result.Groups, group => group.Status == "Diagnosed" && group.DiagnosisJson is not null);
        Assert.Contains(result.Groups, group => group.Status == "Failed" && group.FailureCode == "local_model_unavailable");
    }

    [Fact]
    public async Task Worker_fails_stale_target_before_sending_any_trace_to_model()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "traces.db"));
        var trace = CreateTrace("question", "not_found");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, true, TestContext.Current.CancellationToken);
        int snapshotReads = 0;
        var service = new SparkyTraceReviewService(store, _ =>
            CreateSnapshot(Interlocked.Increment(ref snapshotReads) == 1 ? "target-dev-r1" : "new-dev-revision"));
        SparkyReviewRunDetails started = await service.StartAsync(CreateStartRequest([trace.RequestId]), TestContext.Current.CancellationToken);
        var analyzer = new DelegateAnalyzer((_, _) => throw new InvalidOperationException("Must not call analyzer."));
        var worker = CreateWorker(store, service, analyzer);

        await worker.ProcessQueuedRunsOnceAsync(TestContext.Current.CancellationToken);

        SparkyReviewRun? run = await store.GetReviewRunAsync(started.Run.RunId, SparkyApiProfile.Dev, TestContext.Current.CancellationToken);
        Assert.NotNull(run);
        Assert.Equal(SparkyReviewRunStatus.Failed, run.Status);
        Assert.Equal("dev_target_changed", run.FailureCode);
        Assert.Equal(0, analyzer.CallCount);
    }

    private static SparkyTraceReviewWorker CreateWorker(
        SparkyTraceStore store,
        SparkyTraceReviewService service,
        ISparkyTraceReviewAnalyzer analyzer) => new(
        store, service, analyzer, new SparkyConcurrencyLimiter(), globalConcurrencyLimit: 2,
        NullLogger<SparkyTraceReviewWorker>.Instance);

    private static SparkyTraceReviewStartRequest CreateStartRequest(IReadOnlyList<Guid> ids) => new(
        new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 20), ids);

    private static Perpetuum.ItemStatsExporter.SparkyTraceEvent CreateTrace(string question, string outcome) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "AI", "answer", outcome, DateTimeOffset.UtcNow,
            SearchQuery: question, EffectiveIntent: "MechanicsLore", EffectiveFocus: "Question",
            ResolverCategory: "lore", ResolverOutcome: outcome, SelectedSourceIds: ["lore-archer"],
            Question: question, Answer: "A recorded answer.");

    private static SparkyProfileSnapshot CreateSnapshot(string revision = "target-dev-r1")
    {
        const string version = "bundle-1234567890abcdef";
        var bundle = new SparkyKnowledgeBundle(SparkyKnowledgeBundle.CurrentSchemaVersion,
            new SparkyBundleManifest(version, "revision", DateTimeOffset.UtcNow,
                new Dictionary<int, string> { [0] = "english-hash" }, new Dictionary<string, string>()),
            [new SparkySupportedLanguage(0, "English", "english-hash", new Dictionary<string, string>())],
            [], [], [], new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));
        var configuration = SparkyProfileDraft.CreateDefault("test-model", version, 2000, 500, 30, 2, true, 30, 90);
        return new SparkyProfileSnapshot(SparkyApiProfile.Dev, revision, DateTimeOffset.UtcNow, configuration, bundle);
    }

    private sealed class DelegateAnalyzer(Func<SparkyReviewAnalyzerInput, int, Task<SparkyReviewAnalysisResult>> handler)
        : ISparkyTraceReviewAnalyzer
    {
        public int CallCount { get; private set; }

        public Task<SparkyReviewAnalysisResult> AnalyzeGroupAsync(SparkyReviewAnalyzerInput input, CancellationToken cancellationToken = default) =>
            handler(input, ++CallCount);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sparky-review-worker-" + Guid.NewGuid().ToString("N"));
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
