using Perpetuum.ItemStatsExporter;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceReviewStoreTests
{
    [Fact]
    public async Task Preview_counts_cover_all_matches_not_only_the_displayed_page()
    {
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "preview.db"));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid capturedId = Guid.NewGuid();
        Guid metadataId = Guid.NewGuid();
        await store.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), capturedId, "Discord", "answer", "answered",
            now.AddMinutes(-1), Question: "Question with captured text?", Answer: "Captured answer."),
            SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        await store.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), metadataId, "Discord", "retrieval", "not_found",
            now, ResolverOutcome: "not_found"), SparkyApiProfile.Dev, captureContent: false, TestContext.Current.CancellationToken);

        SparkyTraceReviewPreview preview = await store.PreviewTraceReviewAsync(
            new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 1), TestContext.Current.CancellationToken);

        Assert.Equal(2, preview.MatchedCount);
        Assert.Single(preview.Traces);
        Assert.Equal(1, preview.CapturedContentCount);
        Assert.Equal(1, preview.MetadataOnlyCount);
        Assert.Equal(1, preview.CountsByOutcome["answered"]);
        Assert.Equal(1, preview.CountsByOutcome["not_found"]);
    }

    [Fact]
    public async Task Legacy_trace_and_evaluation_survive_additive_migration_with_new_status_and_non_golden_default()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        string databasePath = Path.Combine(temp.Path, "legacy.db");
        string connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false
        }.ToString();
        Directory.CreateDirectory(temp.Path);

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Trace (
                    Environment TEXT NOT NULL, EventId TEXT NOT NULL, RequestId TEXT NOT NULL,
                    Source TEXT NOT NULL, Stage TEXT NOT NULL, Outcome TEXT NOT NULL,
                    RecordedAtUtc TEXT NOT NULL, ElapsedMilliseconds INTEGER NULL, DetailCode TEXT NULL,
                    Intent TEXT NULL, Focus TEXT NULL, SearchQuery TEXT NULL, EntityCandidatesJson TEXT NULL,
                    SelectedSourceIdsJson TEXT NULL, ModelId TEXT NULL, ConfigRevision TEXT NULL,
                    BundleVersion TEXT NULL, Question TEXT NULL, Answer TEXT NULL, FinishStatus TEXT NULL,
                    MetadataHash TEXT NOT NULL, PRIMARY KEY (Environment, EventId));
                INSERT INTO Trace (Environment, EventId, RequestId, Source, Stage, Outcome, RecordedAtUtc, Question, Answer, MetadataHash)
                VALUES ('Dev', '10000000-0000-0000-0000-000000000101', '20000000-0000-0000-0000-000000000101',
                        'Discord', 'answer', 'answered', '2026-10-17T12:00:00.0000000+00:00', 'Who is Theseus?', 'A recorded answer.', 'legacy');
                CREATE TABLE EvaluationExample (
                    Environment TEXT NOT NULL, ExampleId TEXT NOT NULL, RequestId TEXT NOT NULL,
                    Question TEXT NULL, ExpectedIntent TEXT NULL, ExpectedPropertiesJson TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL, PRIMARY KEY (Environment, ExampleId));
                INSERT INTO EvaluationExample (Environment, ExampleId, RequestId, Question, ExpectedIntent, ExpectedPropertiesJson, CreatedAtUtc)
                VALUES ('Dev', '30000000-0000-0000-0000-000000000101', '20000000-0000-0000-0000-000000000101',
                        'Who is Theseus?', 'MechanicsLore', '["entity:Theseus"]', '2026-10-17T12:00:00.0000000+00:00');
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var store = new SparkyTraceStore(databasePath);
        ISparkyTraceReviewRepository repository = store;
        Guid requestId = Guid.Parse("20000000-0000-0000-0000-000000000101");

        SparkyReviewStatus status = await repository.GetTraceReviewStatusAsync(requestId, SparkyApiProfile.Dev, cancellationToken);
        var trace = Assert.Single((await store.GetTraceAsync(requestId, SparkyApiProfile.Dev, cancellationToken))!.Events);
        var evaluation = Assert.Single(await store.GetEvaluationExamplesAsync(SparkyApiProfile.Dev, cancellationToken: cancellationToken));

        Assert.Equal(SparkyReviewStatus.New, status);
        Assert.Equal("Who is Theseus?", trace.Question);
        Assert.Equal("A recorded answer.", trace.Answer);
        Assert.False(evaluation.IsGolden);
    }

    [Fact]
    public async Task Review_run_claim_is_exclusive_and_restart_preserves_groups()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        string databasePath = Path.Combine(temp.Path, "review.db");
        var store = new SparkyTraceStore(databasePath);
        Guid requestId = Guid.NewGuid();
        await store.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), requestId, "Discord", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer."), SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        ISparkyTraceReviewRepository repository = store;
        var filter = new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 20);
        var runRequest = new SparkyReviewRunCreateRequest(Guid.NewGuid(), SparkyApiProfile.Dev, filter, [requestId]);

        SparkyReviewRun run = await repository.CreateReviewRunAsync(runRequest, cancellationToken);
        var group = new SparkyReviewGroup(
            Guid.NewGuid(), run.RunId, SparkyApiProfile.Dev, "signature-1", "incomplete", [requestId],
            DiagnosisJson: "{}", Attempt: 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            SourceRevisionId: "dev-r2", SourceBundleVersion: "bundle-b", SourceVersionsCaptured: true);
        await repository.SaveReviewGroupAsync(group, cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await repository.CreateReviewRunAsync(runRequest with { RunId = Guid.NewGuid() }, cancellationToken));

        await repository.UpdateReviewRunAsync(new SparkyReviewRunUpdate(
            run.RunId, SparkyApiProfile.Dev, SparkyReviewRunStatus.Running, 0, 1), cancellationToken);

        var reopened = new SparkyTraceStore(databasePath);
        await reopened.RecoverInterruptedRunsAsync(cancellationToken);
        SparkyReviewRun? recovered = await reopened.GetReviewRunAsync(run.RunId, SparkyApiProfile.Dev, cancellationToken);
        Assert.NotNull(recovered);
        Assert.Equal(SparkyReviewRunStatus.Interrupted, recovered.Status);
        SparkyReviewGroup recoveredGroup = Assert.Single(await reopened.GetReviewGroupsAsync(run.RunId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Equal(requestId, recoveredGroup.TraceRequestIds.Single());
        Assert.Equal("dev-r2", recoveredGroup.SourceRevisionId);
        Assert.Equal("bundle-b", recoveredGroup.SourceBundleVersion);
        Assert.True(recoveredGroup.SourceVersionsCaptured);
    }

    [Fact]
    public async Task Golden_expectation_edits_append_a_revision_instead_of_overwriting_history()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        string databasePath = Path.Combine(temp.Path, "golden.db");
        var store = new SparkyTraceStore(databasePath);
        Guid requestId = Guid.NewGuid();
        await store.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), requestId, "Discord", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer."), SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        SparkyEvaluationExample? example = await store.CreateEvaluationExampleAsync(
            requestId, SparkyApiProfile.Dev, "MechanicsLore", ["entity:Theseus"], cancellationToken);
        Assert.NotNull(example);
        ISparkyTraceReviewRepository repository = store;

        SparkyGoldenEvaluationRevision first = await repository.MarkEvaluationGoldenAsync(
            example.ExampleId, SparkyApiProfile.Dev, "reviewed baseline", cancellationToken: cancellationToken);
        SparkyGoldenEvaluationRevision second = await repository.CreateGoldenSuccessorAsync(
            first.ExampleId, SparkyApiProfile.Dev,
            new SparkyGoldenExpectation("MechanicsLore", ["entity:Theseus", "source:archer-and-weasel"], null, "Reviewed update"),
            "clarified expected evidence", cancellationToken: cancellationToken);

        IReadOnlyList<SparkyGoldenEvaluationRevision> history =
            await repository.GetGoldenRevisionHistoryAsync(first.GoldenId, SparkyApiProfile.Dev, cancellationToken);
        Assert.Equal(2, history.Count);
        Assert.Equal(1, history[0].RevisionNumber);
        Assert.Equal(2, history[1].RevisionNumber);
        Assert.Equal(first.ExampleId, history[0].ExampleId);
        Assert.Equal(second.ExampleId, history[1].ExampleId);
        IReadOnlyList<SparkyEvaluationExample> examples = await store.GetEvaluationExamplesAsync(SparkyApiProfile.Dev, cancellationToken: cancellationToken);
        Assert.False(Assert.Single(examples, item => item.ExampleId == first.ExampleId).IsGolden);
        Assert.True(Assert.Single(examples, item => item.ExampleId == second.ExampleId).IsGolden);
    }

    [Fact]
    public async Task Candidate_expectation_review_flag_round_trips_and_legacy_candidate_schema_is_migrated()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        string databasePath = Path.Combine(temp.Path, "candidate.db");
        string connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        Directory.CreateDirectory(temp.Path);

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE ReviewGroup (
                    Environment TEXT NOT NULL, RunId TEXT NOT NULL, GroupId TEXT NOT NULL,
                    Signature TEXT NOT NULL, Status TEXT NOT NULL, TraceRequestIdsJson TEXT NOT NULL,
                    DiagnosisJson TEXT NULL, Attempt INTEGER NOT NULL, FailureCode TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL,
                    PRIMARY KEY (Environment, RunId, GroupId));
                CREATE TABLE ReviewCandidate (
                    Environment TEXT NOT NULL, RunId TEXT NOT NULL, GroupId TEXT NOT NULL, CandidateId TEXT NOT NULL,
                    Status TEXT NOT NULL, PatchJson TEXT NOT NULL, ProvenanceJson TEXT NOT NULL, ExpectationsJson TEXT NULL,
                    OperatorDecision TEXT NULL, OperatorReason TEXT NULL, ReplayId TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL,
                    PRIMARY KEY (Environment, RunId, GroupId, CandidateId));
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var store = new SparkyTraceStore(databasePath);
        var trace = new SparkyTraceEvent(Guid.NewGuid(), Guid.NewGuid(), "Discord", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer.");
        await store.AppendAsync(trace, SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        var filter = new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 10);
        SparkyReviewRun run = await store.CreateReviewRunAsync(new SparkyReviewRunCreateRequest(Guid.NewGuid(), SparkyApiProfile.Dev, filter, [trace.RequestId]), cancellationToken);
        var group = new SparkyReviewGroup(Guid.NewGuid(), run.RunId, SparkyApiProfile.Dev, "sig", "Diagnosed", [trace.RequestId], "{}", 1,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await store.SaveReviewGroupAsync(group, cancellationToken);
        var candidate = new SparkyReviewCandidate(Guid.NewGuid(), run.RunId, group.GroupId, SparkyApiProfile.Dev,
            SparkyReviewCandidateStatus.NeedsExpectations, "{}", "{}", null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        await store.SaveReviewCandidateAsync(candidate, cancellationToken);
        SparkyReviewCandidate stored = Assert.Single(await store.GetReviewCandidatesAsync(run.RunId, group.GroupId, SparkyApiProfile.Dev, cancellationToken));
        Assert.False(stored.ExpectationsReviewed);
        await store.SaveReviewCandidateAsync(stored with { ExpectationsReviewed = true }, cancellationToken);

        stored = Assert.Single(await store.GetReviewCandidatesAsync(run.RunId, group.GroupId, SparkyApiProfile.Dev, cancellationToken));
        Assert.True(stored.ExpectationsReviewed);
        await using var verifyConnection = new SqliteConnection(connectionString);
        await verifyConnection.OpenAsync(cancellationToken);
        await using var verifyCommand = verifyConnection.CreateCommand();
        verifyCommand.CommandText = "PRAGMA table_info(ReviewCandidate);";
        await using var reader = await verifyCommand.ExecuteReaderAsync(cancellationToken);
        var columns = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) columns.Add(reader.GetString(1));
        Assert.Contains("ExpectationsReviewed", columns);
    }

    [Fact]
    public async Task Review_status_is_audited_and_preview_filters_status_without_changing_feedback()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        var store = new SparkyTraceStore(Path.Combine(temp.Path, "preview.db"));
        Guid capturedRequestId = Guid.NewGuid();
        Guid metadataRequestId = Guid.NewGuid();
        await store.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), capturedRequestId, "Discord", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer."), SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        await store.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), metadataRequestId, "Game", "api", "failed", DateTimeOffset.UtcNow,
            Question: "Metadata-only request"), SparkyApiProfile.Dev, captureContent: false, cancellationToken);
        ISparkyTraceReviewRepository repository = store;

        await repository.SetTraceReviewStatusAsync(new SparkyTraceReviewStatusChange(
            SparkyApiProfile.Dev, capturedRequestId, SparkyReviewStatus.Resolved, Note: "verified"), cancellationToken);
        IReadOnlyList<SparkyTraceReviewStatusAudit> audit = await repository.GetTraceReviewStatusHistoryAsync(
            capturedRequestId, SparkyApiProfile.Dev, cancellationToken);
        Assert.Equal(SparkyReviewStatus.Resolved, Assert.Single(audit).Status);

        SparkyTraceReviewPreview preview = await repository.PreviewTraceReviewAsync(
            new SparkyTraceReviewFilter(SparkyApiProfile.Dev, ReviewStatuses: [SparkyReviewStatus.New], MaximumTraceCount: 10), cancellationToken);
        Assert.Equal(1, preview.MatchedCount);
        Assert.Equal(0, preview.CapturedContentCount);
        Assert.Equal(1, preview.MetadataOnlyCount);
        Assert.Equal(metadataRequestId, Assert.Single(preview.Traces).RequestId);
        Assert.Equal(2, (await repository.PreviewTraceReviewAsync(
            new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 10), cancellationToken)).MatchedCount);
    }

    [Fact]
    public async Task Retention_clears_review_text_but_preserves_status_and_metadata_until_linked_trace_expires()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var temp = new TemporaryDirectory();
        string databasePath = Path.Combine(temp.Path, "review-retention.db");
        var store = new SparkyTraceStore(databasePath);
        ISparkyTraceReviewRepository repository = store;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset old = now.AddDays(-31);
        Guid requestId = Guid.NewGuid();
        await store.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), requestId, "Discord", "answer", "answered", old,
            Question: "A private question captured in the trace", Answer: "A private answer captured in the trace."),
            SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        SparkyEvaluationExample? evaluation = await store.CreateEvaluationExampleAsync(requestId, SparkyApiProfile.Dev,
            "MechanicsLore", ["entity:PrivateName"], cancellationToken,
            [new SparkyEvaluationTurn("A private question captured in the trace", "Game", "MechanicsLore", "PrivateName")],
            "private evaluation note");
        Assert.NotNull(evaluation);
        await repository.MarkEvaluationGoldenAsync(evaluation!.ExampleId, SparkyApiProfile.Dev,
            "private golden review reason", cancellationToken: cancellationToken);

        Guid runId = Guid.NewGuid();
        SparkyReviewRun run = await repository.CreateReviewRunAsync(new SparkyReviewRunCreateRequest(
            runId, SparkyApiProfile.Dev, new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 10),
            [requestId], CreatedAtUtc: old), cancellationToken);
        await repository.SetTraceReviewStatusAsync(new SparkyTraceReviewStatusChange(
            SparkyApiProfile.Dev, requestId, SparkyReviewStatus.Resolved, Note: "private review note", ChangedAtUtc: old), cancellationToken);
        Guid groupId = Guid.NewGuid();
        await repository.SaveReviewGroupAsync(new SparkyReviewGroup(groupId, run.RunId, SparkyApiProfile.Dev,
            "signature", "Diagnosed", [requestId], "{\"summary\":\"private captured question\"}", 1, old, old), cancellationToken);
        Guid candidateId = Guid.NewGuid();
        const string patchJson = "{\"type\":\"entity_alias\",\"phrase\":\"private alias phrase\",\"entityKind\":\"item\",\"languageId\":1,\"canonicalDefinitionName\":\"def_item\"}";
        const string provenanceJson = "{\"sourceProfile\":\"Dev\",\"confidence\":\"High\",\"evidenceReferences\":[{\"kind\":\"trace\",\"reference\":\"T1\",\"detail\":\"private trace quote\"}],\"rationale\":\"private captured question rationale\"}";
        const string expectationsJson = "{\"affectedCases\":[{\"traceRequestId\":\"00000000-0000-0000-0000-000000000001\",\"turns\":[{\"question\":\"private captured question\"}]}]}";
        await repository.SaveReviewCandidateAsync(new SparkyReviewCandidate(candidateId, runId, groupId,
            SparkyApiProfile.Dev, SparkyReviewCandidateStatus.NeedsExpectations, patchJson, provenanceJson,
            expectationsJson, "Accepted", "private operator reason", Guid.NewGuid(), old, old, ExpectationsReviewed: true), cancellationToken);

        SparkyTraceRetentionResult contentRetention = await store.ApplyRetentionAsync(
            TimeSpan.FromDays(30), TimeSpan.FromDays(90), now, cancellationToken, SparkyApiProfile.Dev);

        var traceAfterContentRetention = Assert.Single((await store.GetTraceAsync(requestId, SparkyApiProfile.Dev, cancellationToken))!.Events);
        Assert.Null(traceAfterContentRetention.Question);
        Assert.Null(traceAfterContentRetention.Answer);
        Assert.Equal(1, contentRetention.ContentRowsCleared);
        Assert.Equal(SparkyReviewStatus.Resolved, await repository.GetTraceReviewStatusAsync(requestId, SparkyApiProfile.Dev, cancellationToken));
        IReadOnlyList<SparkyTraceReviewStatusAudit> retainedAudit = await repository.GetTraceReviewStatusHistoryAsync(requestId, SparkyApiProfile.Dev, cancellationToken);
        Assert.Equal(2, retainedAudit.Count);
        Assert.All(retainedAudit, audit => Assert.Null(audit.Note));
        Assert.Empty(await store.GetEvaluationExamplesAsync(SparkyApiProfile.Dev, cancellationToken: cancellationToken));
        await using (var verifyConnection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false
        }.ToString()))
        {
            await verifyConnection.OpenAsync(cancellationToken);
            await using var verifyCommand = verifyConnection.CreateCommand();
            verifyCommand.CommandText = "SELECT Question, TurnsJson, Note FROM EvaluationExample WHERE ExampleId = $exampleId;";
            verifyCommand.Parameters.AddWithValue("$exampleId", evaluation.ExampleId.ToString("D"));
            await using var verifyReader = await verifyCommand.ExecuteReaderAsync(cancellationToken);
            Assert.True(await verifyReader.ReadAsync(cancellationToken));
            Assert.True(verifyReader.IsDBNull(0));
            Assert.True(verifyReader.IsDBNull(1));
            Assert.True(verifyReader.IsDBNull(2));
        }
        Assert.Null(Assert.Single(await repository.GetGoldenRevisionHistoryForExampleAsync(
            evaluation.ExampleId, SparkyApiProfile.Dev, cancellationToken)).Reason);
        Assert.Null((await repository.PreviewTraceReviewAsync(new SparkyTraceReviewFilter(SparkyApiProfile.Dev, MaximumTraceCount: 10), cancellationToken)).Traces.Single().Question);
        Assert.Null(Assert.Single(await repository.GetReviewGroupsAsync(runId, SparkyApiProfile.Dev, cancellationToken)).DiagnosisJson);
        SparkyReviewCandidate retainedCandidate = Assert.Single(await repository.GetReviewCandidatesAsync(runId, groupId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Equal(patchJson, retainedCandidate.PatchJson);
        Assert.Null(retainedCandidate.ExpectationsJson);
        Assert.Null(retainedCandidate.OperatorReason);
        Assert.False(retainedCandidate.ExpectationsReviewed);
        Assert.DoesNotContain("private trace quote", retainedCandidate.ProvenanceJson, StringComparison.Ordinal);
        Assert.DoesNotContain("private captured question rationale", retainedCandidate.ProvenanceJson, StringComparison.Ordinal);

        SparkyTraceRetentionResult metadataRetention = await store.ApplyRetentionAsync(
            TimeSpan.FromDays(30), TimeSpan.FromDays(90), now.AddDays(91), cancellationToken, SparkyApiProfile.Dev);

        Assert.Equal(7, metadataRetention.MetadataRowsDeleted);
        Assert.Null(await store.GetTraceAsync(requestId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Equal(SparkyReviewStatus.New, await repository.GetTraceReviewStatusAsync(requestId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Empty(await repository.GetTraceReviewStatusHistoryAsync(requestId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Empty(await store.GetEvaluationExamplesAsync(SparkyApiProfile.Dev, cancellationToken: cancellationToken));
        Assert.Empty(await repository.GetGoldenRevisionHistoryForExampleAsync(evaluation.ExampleId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Null(await repository.GetReviewRunAsync(runId, SparkyApiProfile.Dev, cancellationToken));
        Assert.Empty(await repository.GetReviewGroupsAsync(runId, SparkyApiProfile.Dev, cancellationToken));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "sparky-review-tests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
