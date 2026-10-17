using Perpetuum.ItemStatsExporter;
using Xunit;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceReviewReplayTests
{
    [Fact]
    public void Structured_expectations_pass_without_comparing_answer_wording()
    {
        var expected = new SparkyEvaluationTurn(
            "Who is Nia?", "Game", "MechanicsLore", "Nia", ["lore-nia"],
            ExpectedProperties: ["resolver:resolved"]);
        var output = new SparkyReplayOutput(
            "answered", "MechanicsLore", ["Nia"], ["lore-nia"], "A different but correct wording.",
            "Game", ResolverOutcome: "resolved");

        IReadOnlyList<SparkyReplayAssertion> assertions = SparkyReviewReplayEvaluator.EvaluateTurn(expected, output, null);

        Assert.NotEmpty(assertions);
        Assert.All(assertions, assertion => Assert.True(assertion.Passed));
        Assert.DoesNotContain(assertions, assertion => assertion.Name.Contains("answer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Structured_mismatches_fail_but_fact_phrases_require_an_operator_verdict()
    {
        var expected = new SparkyEvaluationTurn(
            "Who is Nia?", "Game", "MechanicsLore", "Nia", ["lore-nia"],
            RequiredFacts: ["served in the 3rd fleet"],
            ForbiddenClaims: ["was a CEO"],
            ExpectedProperties: ["mystery:operator-defined"]);
        var output = new SparkyReplayOutput(
            "answered", "MechanicsLore", ["Nia"], ["lore-other"], "Nia served in another fleet.",
            "Game", ResolverOutcome: "resolved");

        IReadOnlyList<SparkyReplayAssertion> pending = SparkyReviewReplayEvaluator.EvaluateTurn(expected, output, null);

        Assert.Contains(pending, assertion => assertion.Name == "source_id" && assertion.Passed == false);
        Assert.Contains(pending, assertion => assertion.RequiresOperatorChecklist && assertion.Passed is null);
        Assert.All(pending.Where(assertion => assertion.RequiresOperatorChecklist), assertion => Assert.Null(assertion.OperatorVerdict));

        IReadOnlyList<SparkyReplayAssertion> rejectedChecklist = SparkyReviewReplayEvaluator.EvaluateTurn(expected, output, false);
        Assert.All(rejectedChecklist.Where(assertion => assertion.RequiresOperatorChecklist), assertion => Assert.False(assertion.Passed));
    }

    [Fact]
    public void Empty_semantic_expectations_require_manual_answer_review()
    {
        var expected = new SparkyEvaluationTurn("What is this?");
        var output = new SparkyReplayOutput("answered", "MechanicsLore", [], [], "Some answer.", "Game");

        IReadOnlyList<SparkyReplayAssertion> assertions = SparkyReviewReplayEvaluator.EvaluateTurn(expected, output, null);

        var checklist = Assert.Single(assertions, assertion => assertion.RequiresOperatorChecklist);
        Assert.Equal("answer_review", checklist.Name);
        Assert.Null(checklist.Passed);
    }

    [Fact]
    public async Task Candidate_replay_uses_three_isolated_Dev_contexts_and_persists_without_saving_a_revision()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        using var certificate = CreateCertificate();
        var bundle = CreateBundle();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "traces.db"));
        var options = CreateOptions(temp.Path, certificate);
        var profiles = new SparkyProfileManager(store, new FakeCatalog(bundle), options, bundle);
        await profiles.InitializeAsync(cancellationToken);
        Assert.True(profiles.TryGetSnapshot(SparkyApiProfile.Dev, out var active));
        var targetDraft = await profiles.SaveDraftAsync(
            SparkyApiProfile.Dev,
            active.Configuration with { PersonaStyle = "Concise field notes." },
            "target draft",
            cancellationToken);
        Assert.True(targetDraft.Success);
        Assert.True(profiles.TryGetTargetSnapshot(SparkyApiProfile.Dev, out var target));

        var answerer = new FakeAnswerer();
        var service = new SparkyReplayService(store, profiles, new SparkyConcurrencyLimiter(), options, answerer);
        Guid caseId = Guid.NewGuid();
        var turns = new[]
        {
            new SparkyEvaluationTurn("Who is Nia?", "Game", "MechanicsLore", "Nia", ["lore-nia"]),
            new SparkyEvaluationTurn("And what did she do?", "Game", "MechanicsLore", "Nia", ["lore-nia"])
        };

        SparkyReplayRun replay = await service.RunCandidateAsync(
            target.RevisionId,
            "review-candidate-ephemeral",
            target.Configuration with { AnswerTemperature = 0.4 },
            [new SparkyReviewReplayCase(caseId, turns, IsGolden: false)],
            SparkyLiveKnowledgeFixtures.SeasonSampleV1,
            cancellationToken);
        SparkyReplayRun? persisted = await store.GetReplayAsync(replay.ReplayId, SparkyApiProfile.Dev, cancellationToken);

        Assert.Equal(active.RevisionId, replay.ActiveRevisionId);
        Assert.Equal("review-candidate-ephemeral", replay.CandidateRevisionId);
        Assert.Equal(targetDraft.RevisionId, replay.Results[0].Baseline!.Metadata!.ProfileRevisionId);
        Assert.Equal(6, answerer.Calls);
        Assert.Empty(answerer.Contexts[0]);
        Assert.Empty(answerer.Contexts[2]);
        Assert.Empty(answerer.Contexts[4]);
        Assert.Contains(target.RevisionId, answerer.Contexts[3][1].Content);
        Assert.Equal("Game", replay.Results[0].Turns![1].Candidate.Scope);
        Assert.All(replay.Results[0].Assertions!, assertion => Assert.True(assertion.Passed));
        Assert.Same(answerer.LiveKnowledgeViews[0], answerer.LiveKnowledgeViews[2]);
        Assert.Same(answerer.LiveKnowledgeViews[2], answerer.LiveKnowledgeViews[4]);
        Assert.NotNull(persisted);
        Assert.Equal(replay.ReplayId, persisted.ReplayId);
        Assert.Equal(active.RevisionId, profiles.GetSummaries().Single(profile => profile.Profile == "Dev").ActiveRevisionId);
        Assert.Equal(targetDraft.RevisionId, profiles.GetSummaries().Single(profile => profile.Profile == "Dev").DraftRevisionId);
    }

    private static SparkyServiceOptions CreateOptions(string root, X509Certificate2 certificate) => new(
        Path.Combine(root, "legacy.json"), new Uri("https://127.0.0.1:5080/"), certificate,
        "dev-token-that-is-long-enough-for-this-test", "http://localhost:1234/v1", "test-model", null,
        8192, 2000, 2000, 700, TimeSpan.FromSeconds(20), 2, null, null,
        Path.Combine(root, "traces.db"));

    private static SparkyKnowledgeBundle CreateBundle() => new(
        SparkyKnowledgeBundle.CurrentSchemaVersion,
        new SparkyBundleManifest("review-replay-bundle", "review-replay-content", DateTimeOffset.UtcNow,
            new Dictionary<int, string>(), new Dictionary<string, string> { ["test"] = "test" }),
        [new SparkySupportedLanguage(0, "English", "en", new Dictionary<string, string>())],
        [], [], [], new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=sparky-review-replay-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private sealed class FakeAnswerer : ISparkyReplayAnswerer
    {
        public List<IReadOnlyList<SparkyConversationTurn>> Contexts { get; } = [];
        public List<SparkyLiveKnowledgeReadView?> LiveKnowledgeViews { get; } = [];
        public int Calls => Contexts.Count;

        public Task<SparkyReplayStep> AnswerAsync(
            string question,
            SparkyProfileSnapshot snapshot,
            IReadOnlyList<SparkyConversationTurn> contextTurns,
            string? contextSummary,
            SparkyPendingClarification? pendingClarification,
            CancellationToken cancellationToken,
            SparkyLiveKnowledgeReadView? liveKnowledge)
        {
            Contexts.Add(contextTurns.ToArray());
            LiveKnowledgeViews.Add(liveKnowledge);
            string answer = $"answer from {snapshot.RevisionId}";
            var output = new SparkyReplayOutput(
                "answered", "MechanicsLore", ["Nia"], ["lore-nia"], answer, "Game", Metadata: new SparkyReplayProfileMetadata(
                    snapshot.Configuration.ModelId, snapshot.RevisionId, snapshot.Bundle.Manifest.BundleVersion,
                    snapshot.Configuration.AnswerTemperature, snapshot.Configuration.AnswerTopP,
                    snapshot.Configuration.ConversationHistoryTurns, snapshot.Configuration.ConversationHistoryCharacters),
                EffectiveIntent: "MechanicsLore", ResolverOutcome: "resolved");
            return Task.FromResult(new SparkyReplayStep(output, new SparkyConversationUpdate(null, null, null)));
        }
    }

    private sealed class FakeCatalog(SparkyKnowledgeBundle bundle) : ISparkyBundleCatalog
    {
        public void RegisterExisting(string version, string path, SparkyKnowledgeBundle existing) { }
        public IReadOnlyList<SparkyBundleInfo> List() => [];
        public SparkyKnowledgeBundle GetRequired(string version) => bundle;
        public Task<SparkyBundleInfo> StageAsync(Stream input, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sparky-review-replay-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
