using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Perpetuum.ItemStatsExporter;

internal sealed partial class SparkyTraceStore
{
    private const int MaximumReviewTraces = SparkyTraceReviewLimits.MaximumTracesPerRun;
    private const int MaximumReviewJsonCharacters = 128_000;
    private const int MaximumReviewNoteCharacters = 1_000;
    private static readonly JsonSerializerOptions ReviewJsonOptions = new(JsonSerializerDefaults.Web);

    private static void InitializeReviewSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS TraceReviewStatus (
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                RequestId TEXT NOT NULL,
                Status TEXT NOT NULL CHECK (Status IN ('New', 'InReview', 'Resolved', 'Deferred')),
                UpdatedAtUtc TEXT NOT NULL,
                Note TEXT NULL,
                PRIMARY KEY (Environment, RequestId)
            );
            CREATE TABLE IF NOT EXISTS TraceReviewStatusAudit (
                AuditId TEXT PRIMARY KEY,
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                RequestId TEXT NOT NULL,
                PreviousStatus TEXT NULL,
                Status TEXT NOT NULL CHECK (Status IN ('New', 'InReview', 'Resolved', 'Deferred')),
                Actor TEXT NOT NULL,
                Note TEXT NULL,
                ReviewRunId TEXT NULL,
                ChangedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_TraceReviewStatusAudit_Request
                ON TraceReviewStatusAudit (Environment, RequestId, ChangedAtUtc, AuditId);

            CREATE TABLE IF NOT EXISTS ReviewRun (
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                RunId TEXT NOT NULL,
                Status TEXT NOT NULL CHECK (Status IN ('Queued', 'Running', 'Interrupted', 'Completed', 'Cancelled', 'Failed')),
                FilterJson TEXT NOT NULL,
                SelectedTraceIdsJson TEXT NOT NULL,
                SourceRevisionId TEXT NULL,
                SourceBundleVersion TEXT NULL,
                TargetDevRevisionId TEXT NULL,
                TargetDevBundleVersion TEXT NULL,
                CompletedGroupCount INTEGER NOT NULL DEFAULT 0,
                TotalGroupCount INTEGER NOT NULL DEFAULT 0,
                FailureCode TEXT NULL,
                CancelRequested INTEGER NOT NULL DEFAULT 0,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                StartedAtUtc TEXT NULL,
                CompletedAtUtc TEXT NULL,
                PRIMARY KEY (Environment, RunId)
            );
            CREATE INDEX IF NOT EXISTS IX_ReviewRun_Status
                ON ReviewRun (Status, CreatedAtUtc);
            CREATE TABLE IF NOT EXISTS ReviewRunTrace (
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                RunId TEXT NOT NULL,
                RequestId TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0, 1)),
                ClaimedAtUtc TEXT NOT NULL,
                PRIMARY KEY (Environment, RunId, RequestId),
                FOREIGN KEY (Environment, RunId) REFERENCES ReviewRun(Environment, RunId) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_ReviewRunTrace_ActiveRequest
                ON ReviewRunTrace (Environment, RequestId) WHERE IsActive = 1;

            CREATE TABLE IF NOT EXISTS ReviewGroup (
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                RunId TEXT NOT NULL,
                GroupId TEXT NOT NULL,
                Signature TEXT NOT NULL,
                Status TEXT NOT NULL,
                TraceRequestIdsJson TEXT NOT NULL,
                DiagnosisJson TEXT NULL,
                Attempt INTEGER NOT NULL,
                FailureCode TEXT NULL,
                SourceRevisionId TEXT NULL,
                SourceBundleVersion TEXT NULL,
                SourceVersionsCaptured INTEGER NOT NULL DEFAULT 0 CHECK (SourceVersionsCaptured IN (0, 1)),
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                PRIMARY KEY (Environment, RunId, GroupId),
                FOREIGN KEY (Environment, RunId) REFERENCES ReviewRun(Environment, RunId) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_ReviewGroup_Run
                ON ReviewGroup (Environment, RunId, CreatedAtUtc, GroupId);

            CREATE TABLE IF NOT EXISTS ReviewCandidate (
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                RunId TEXT NOT NULL,
                GroupId TEXT NOT NULL,
                CandidateId TEXT NOT NULL,
                Status TEXT NOT NULL CHECK (Status IN ('Proposed', 'NeedsExpectations', 'Validating', 'Validated', 'Regression', 'Blocked', 'Accepted', 'Rejected', 'Deferred', 'Stale')),
                PatchJson TEXT NOT NULL,
                ProvenanceJson TEXT NOT NULL,
                ExpectationsJson TEXT NULL,
                OperatorDecision TEXT NULL,
                OperatorReason TEXT NULL,
                ReplayId TEXT NULL,
                ExpectationsReviewed INTEGER NOT NULL DEFAULT 0 CHECK (ExpectationsReviewed IN (0, 1)),
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                PRIMARY KEY (Environment, RunId, GroupId, CandidateId),
                FOREIGN KEY (Environment, RunId, GroupId) REFERENCES ReviewGroup(Environment, RunId, GroupId) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_ReviewCandidate_Group
                ON ReviewCandidate (Environment, RunId, GroupId, CreatedAtUtc, CandidateId);

            CREATE TABLE IF NOT EXISTS GoldenEvaluationRevision (
                Environment TEXT NOT NULL CHECK (Environment IN ('Dev', 'Live')),
                GoldenId TEXT NOT NULL,
                RevisionNumber INTEGER NOT NULL CHECK (RevisionNumber > 0),
                ExampleId TEXT NOT NULL,
                PreviousExampleId TEXT NULL,
                IsCurrent INTEGER NOT NULL CHECK (IsCurrent IN (0, 1)),
                Action TEXT NOT NULL CHECK (Action IN ('Marked', 'Revised', 'Unmarked')),
                Actor TEXT NOT NULL,
                Reason TEXT NULL,
                CreatedAtUtc TEXT NOT NULL,
                PRIMARY KEY (Environment, GoldenId, RevisionNumber)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_GoldenEvaluationRevision_Current
                ON GoldenEvaluationRevision (Environment, GoldenId) WHERE IsCurrent = 1;
            CREATE INDEX IF NOT EXISTS IX_GoldenEvaluationRevision_Example
                ON GoldenEvaluationRevision (Environment, ExampleId, IsCurrent);
            """;
        command.ExecuteNonQuery();

        EnsureColumn(connection, "ReviewGroup", "SourceRevisionId", "TEXT NULL");
        EnsureColumn(connection, "ReviewGroup", "SourceBundleVersion", "TEXT NULL");
        EnsureColumn(connection, "ReviewGroup", "SourceVersionsCaptured", "INTEGER NOT NULL DEFAULT 0 CHECK (SourceVersionsCaptured IN (0, 1))");

        using var columns = connection.CreateCommand();
        columns.CommandText = "PRAGMA table_info(ReviewCandidate);";
        using var reader = columns.ExecuteReader();
        bool hasExpectationsReviewed = false;
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "ExpectationsReviewed", StringComparison.OrdinalIgnoreCase))
            {
                hasExpectationsReviewed = true;
                break;
            }
        }
        reader.Close();
        if (!hasExpectationsReviewed)
        {
            using var migration = connection.CreateCommand();
            migration.CommandText = "ALTER TABLE ReviewCandidate ADD COLUMN ExpectationsReviewed INTEGER NOT NULL DEFAULT 0 CHECK (ExpectationsReviewed IN (0, 1));";
            migration.ExecuteNonQuery();
        }
    }

    public async Task<SparkyTraceReviewPreview> PreviewTraceReviewAsync(
        SparkyTraceReviewFilter filter,
        CancellationToken cancellationToken = default)
    {
        ValidateFilter(filter);
        int limit = Math.Clamp(filter.MaximumTraceCount, 1, MaximumReviewTraces);
        string statusPredicate = BuildStatusPredicate(filter.ReviewStatuses, out string[] statusParameters);
        string labelPredicate = BuildLabelPredicate(filter.FeedbackLabels, out string[] labelParameters);
        string baseQuery = $"""
            WITH Matching AS (
                SELECT t.RequestId,
                       MIN(t.RecordedAtUtc) AS FirstRecordedAtUtc,
                       MAX(t.RecordedAtUtc) AS LastRecordedAtUtc,
                       (SELECT t2.Source FROM Trace t2 WHERE t2.Environment = t.Environment AND t2.RequestId = t.RequestId ORDER BY t2.RecordedAtUtc DESC, t2.EventId DESC LIMIT 1) AS Source,
                       (SELECT t2.Outcome FROM Trace t2 WHERE t2.Environment = t.Environment AND t2.RequestId = t.RequestId ORDER BY t2.RecordedAtUtc DESC, t2.EventId DESC LIMIT 1) AS Outcome,
                       (SELECT t2.Question FROM Trace t2 WHERE t2.Environment = t.Environment AND t2.RequestId = t.RequestId AND t2.Question IS NOT NULL ORDER BY t2.RecordedAtUtc, t2.EventId LIMIT 1) AS Question,
                       (SELECT t2.Answer FROM Trace t2 WHERE t2.Environment = t.Environment AND t2.RequestId = t.RequestId AND t2.Answer IS NOT NULL ORDER BY t2.RecordedAtUtc DESC, t2.EventId DESC LIMIT 1) AS Answer,
                       EXISTS (SELECT 1 FROM Trace t2 WHERE t2.Environment = t.Environment AND t2.RequestId = t.RequestId AND (t2.Question IS NOT NULL OR t2.Answer IS NOT NULL)) AS ContentAvailable,
                       COALESCE((SELECT s.Status FROM TraceReviewStatus s WHERE s.Environment = t.Environment AND s.RequestId = t.RequestId), 'New') AS ReviewStatus
                FROM Trace t
                WHERE t.Environment = $environment
                  AND ($fromUtc IS NULL OR t.RecordedAtUtc >= $fromUtc)
                  AND ($toUtc IS NULL OR t.RecordedAtUtc <= $toUtc)
                GROUP BY t.Environment, t.RequestId
                HAVING ($source IS NULL OR EXISTS (SELECT 1 FROM Trace s WHERE s.Environment = t.Environment AND s.RequestId = t.RequestId AND s.Source = $source))
                   AND ($outcome IS NULL OR EXISTS (SELECT 1 FROM Trace o WHERE o.Environment = t.Environment AND o.RequestId = t.RequestId AND o.Outcome = $outcome))
                   {labelPredicate}
                   {statusPredicate}
            )
            """;

        var traces = new List<SparkyTraceReviewTrace>();
        int matchedCount;
        int capturedContentCount;
        int metadataOnlyCount;
        var outcomeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var labelCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        await using (var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            await using (var count = connection.CreateCommand())
            {
                count.CommandText = baseQuery + " SELECT COUNT(*), COALESCE(SUM(ContentAvailable), 0) FROM Matching;";
                BindReviewFilter(count, filter, statusParameters, labelParameters);
                await using var reader = await count.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidDataException("The trace-review preview summary is unavailable.");
                matchedCount = reader.GetInt32(0);
                capturedContentCount = reader.GetInt32(1);
                metadataOnlyCount = matchedCount - capturedContentCount;
            }

            await using (var outcomes = connection.CreateCommand())
            {
                outcomes.CommandText = baseQuery + " SELECT COALESCE(Outcome, '(none)'), COUNT(*) FROM Matching GROUP BY Outcome;";
                BindReviewFilter(outcomes, filter, statusParameters, labelParameters);
                await using var reader = await outcomes.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    outcomeCounts[reader.GetString(0)] = reader.GetInt32(1);
            }

            await using (var labels = connection.CreateCommand())
            {
                labels.CommandText = baseQuery + " SELECT Feedback.Label, COUNT(DISTINCT Matching.RequestId) FROM Matching JOIN Feedback ON Feedback.Environment = $environment AND Feedback.RequestId = Matching.RequestId GROUP BY Feedback.Label;";
                BindReviewFilter(labels, filter, statusParameters, labelParameters);
                await using var reader = await labels.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    labelCounts[reader.GetString(0)] = reader.GetInt32(1);
            }

            await using (var query = connection.CreateCommand())
            {
                query.CommandText = baseQuery + " SELECT RequestId, FirstRecordedAtUtc, LastRecordedAtUtc, Source, Outcome, Question, Answer, ContentAvailable, ReviewStatus FROM Matching ORDER BY LastRecordedAtUtc DESC, RequestId LIMIT $limit;";
                BindReviewFilter(query, filter, statusParameters, labelParameters);
                query.Parameters.AddWithValue("$limit", limit);
                var projected = new List<(Guid RequestId, DateTimeOffset First, DateTimeOffset Last, string? Source, string? Outcome, string? Question, string? Answer, bool ContentAvailable, SparkyReviewStatus Status)>();
                await using (var reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        Guid requestId = Guid.Parse(reader.GetString(0));
                        string? outcome = ReadNullableString(reader, 4);
                        projected.Add((requestId,
                            ParseReviewTimestamp(reader.GetString(1)), ParseReviewTimestamp(reader.GetString(2)),
                            ReadNullableString(reader, 3), outcome, ReadNullableString(reader, 5), ReadNullableString(reader, 6),
                            reader.GetInt64(7) != 0, Enum.Parse<SparkyReviewStatus>(reader.GetString(8), ignoreCase: false)));
                    }
                }

                foreach (var trace in projected)
                {
                    IReadOnlyList<string> labels = await GetFeedbackLabelsAsync(trace.RequestId, filter.Profile, cancellationToken).ConfigureAwait(false);
                    traces.Add(new SparkyTraceReviewTrace(trace.RequestId, filter.Profile, trace.First, trace.Last,
                        trace.Source, trace.Outcome, trace.Question, trace.Answer, trace.ContentAvailable, trace.Status, labels));
                }
            }
        }

        return new SparkyTraceReviewPreview(
            filter.Profile,
            matchedCount,
            capturedContentCount,
            metadataOnlyCount,
            labelCounts,
            outcomeCounts,
            traces);
    }

    public async Task<SparkyReviewStatus> GetTraceReviewStatusAsync(
        Guid requestId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        ValidateTraceKey(requestId, profile);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status FROM TraceReviewStatus WHERE Environment = $environment AND RequestId = $requestId;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
        string? status = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return status is null ? SparkyReviewStatus.New : Enum.Parse<SparkyReviewStatus>(status, ignoreCase: false);
    }

    public async Task<SparkyTraceReviewStatusAudit> SetTraceReviewStatusAsync(
        SparkyTraceReviewStatusChange change,
        CancellationToken cancellationToken = default)
    {
        ValidateTraceKey(change.RequestId, change.Profile);
        ValidateAuditActorAndNote(change.Actor, change.Note);
        if (!Enum.IsDefined(change.Status))
            throw new ArgumentException("The trace review status is invalid.", nameof(change));

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SparkyReviewStatus? previous = await ReadTraceReviewStatusAsync(connection, (SqliteTransaction)transaction, change.RequestId, change.Profile, cancellationToken).ConfigureAwait(false);
        if (!await TraceExistsAsync(connection, (SqliteTransaction)transaction, change.RequestId, change.Profile, cancellationToken).ConfigureAwait(false))
            throw new KeyNotFoundException("The trace does not exist.");

        DateTimeOffset changedAt = NormalizeUtc(change.ChangedAtUtc ?? DateTimeOffset.UtcNow);
        await using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = (SqliteTransaction)transaction;
            upsert.CommandText = """
                INSERT INTO TraceReviewStatus (Environment, RequestId, Status, UpdatedAtUtc, Note)
                VALUES ($environment, $requestId, $status, $updatedAtUtc, $note)
                ON CONFLICT(Environment, RequestId) DO UPDATE SET Status = excluded.Status, UpdatedAtUtc = excluded.UpdatedAtUtc, Note = excluded.Note;
                """;
            BindTraceStatus(upsert, change.Profile, change.RequestId, change.Status, changedAt, change.Note);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var audit = new SparkyTraceReviewStatusAudit(
            Guid.NewGuid(), change.Profile, change.RequestId, previous, change.Status,
            change.Actor, change.Note, change.ReviewRunId, changedAt);
        await InsertStatusAuditAsync(connection, (SqliteTransaction)transaction, audit, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return audit;
    }

    public async Task<IReadOnlyList<SparkyTraceReviewStatusAudit>> GetTraceReviewStatusHistoryAsync(
        Guid requestId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        ValidateTraceKey(requestId, profile);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AuditId, PreviousStatus, Status, Actor, Note, ReviewRunId, ChangedAtUtc
            FROM TraceReviewStatusAudit WHERE Environment = $environment AND RequestId = $requestId
            ORDER BY ChangedAtUtc, AuditId;
            """;
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
        var audits = new List<SparkyTraceReviewStatusAudit>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            audits.Add(new SparkyTraceReviewStatusAudit(
                Guid.Parse(reader.GetString(0)), profile, requestId,
                reader.IsDBNull(1) ? null : Enum.Parse<SparkyReviewStatus>(reader.GetString(1), false),
                Enum.Parse<SparkyReviewStatus>(reader.GetString(2), false), reader.GetString(3),
                ReadNullableString(reader, 4), ReadNullableGuid(reader, 5), ParseReviewTimestamp(reader.GetString(6))));
        }
        return audits;
    }

    public async Task<SparkyReviewRun> CreateReviewRunAsync(
        SparkyReviewRunCreateRequest request,
        CancellationToken cancellationToken = default) =>
        await CreateReviewRunWithGroupsAsync(request, [], cancellationToken).ConfigureAwait(false);

    public async Task<SparkyReviewRun> CreateReviewRunWithGroupsAsync(
        SparkyReviewRunCreateRequest request,
        IReadOnlyList<SparkyReviewGroup> groups,
        CancellationToken cancellationToken = default)
    {
        ValidateRunRequest(request);
        if (groups is null || groups.Count > MaximumReviewTraces || groups.Any(group =>
                group.RunId != request.RunId || group.Profile != request.Profile ||
                group.TraceRequestIds.Any(requestId => !request.SelectedTraceRequestIds.Contains(requestId))))
            throw new ArgumentException("Initial review groups do not match the selected traces.", nameof(groups));
        foreach (SparkyReviewGroup group in groups)
            ValidateGroup(group);

        DateTimeOffset createdAt = NormalizeUtc(request.CreatedAtUtc ?? DateTimeOffset.UtcNow);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var active = connection.CreateCommand())
        {
            active.Transaction = (SqliteTransaction)transaction;
            active.CommandText = "SELECT 1 FROM ReviewRun WHERE Status IN ('Queued', 'Running') LIMIT 1;";
            if (await active.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
                throw new InvalidOperationException("A trace review run is already active.");
        }

        var run = new SparkyReviewRun(
            request.RunId, request.Profile, SparkyReviewRunStatus.Queued, request.Filter,
            request.SelectedTraceRequestIds.ToArray(), request.SourceRevisionId, request.SourceBundleVersion,
            request.TargetDevRevisionId, request.TargetDevBundleVersion, 0, 0, null, false, createdAt, createdAt);
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = (SqliteTransaction)transaction;
            insert.CommandText = """
                INSERT INTO ReviewRun (Environment, RunId, Status, FilterJson, SelectedTraceIdsJson,
                    SourceRevisionId, SourceBundleVersion, TargetDevRevisionId, TargetDevBundleVersion,
                    CompletedGroupCount, TotalGroupCount, FailureCode, CancelRequested, CreatedAtUtc, UpdatedAtUtc)
                VALUES ($environment, $runId, 'Queued', $filterJson, $selectedIdsJson,
                    $sourceRevisionId, $sourceBundleVersion, $targetRevisionId, $targetBundleVersion,
                    0, 0, NULL, 0, $createdAtUtc, $createdAtUtc);
                """;
            insert.Parameters.AddWithValue("$environment", request.Profile.ToString());
            insert.Parameters.AddWithValue("$runId", request.RunId.ToString("D"));
            insert.Parameters.AddWithValue("$filterJson", SerializeBounded(request.Filter));
            insert.Parameters.AddWithValue("$selectedIdsJson", SerializeBounded(request.SelectedTraceRequestIds));
            insert.Parameters.AddWithValue("$sourceRevisionId", (object?)request.SourceRevisionId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$sourceBundleVersion", (object?)request.SourceBundleVersion ?? DBNull.Value);
            insert.Parameters.AddWithValue("$targetRevisionId", (object?)request.TargetDevRevisionId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$targetBundleVersion", (object?)request.TargetDevBundleVersion ?? DBNull.Value);
            insert.Parameters.AddWithValue("$createdAtUtc", FormatTimestamp(createdAt));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (SparkyReviewGroup group in groups)
        {
            await using var insertGroup = connection.CreateCommand();
            insertGroup.Transaction = (SqliteTransaction)transaction;
            insertGroup.CommandText = """
                INSERT INTO ReviewGroup (Environment, RunId, GroupId, Signature, Status, TraceRequestIdsJson, DiagnosisJson, Attempt, FailureCode, CreatedAtUtc, UpdatedAtUtc)
                VALUES ($environment, $runId, $groupId, $signature, $status, $traceIds, $diagnosis, $attempt, $failureCode, $createdAt, $updatedAt);
                """;
            insertGroup.Parameters.AddWithValue("$environment", group.Profile.ToString());
            insertGroup.Parameters.AddWithValue("$runId", group.RunId.ToString("D"));
            insertGroup.Parameters.AddWithValue("$groupId", group.GroupId.ToString("D"));
            insertGroup.Parameters.AddWithValue("$signature", group.Signature);
            insertGroup.Parameters.AddWithValue("$status", group.Status);
            insertGroup.Parameters.AddWithValue("$traceIds", SerializeBounded(group.TraceRequestIds));
            insertGroup.Parameters.AddWithValue("$diagnosis", (object?)group.DiagnosisJson ?? DBNull.Value);
            insertGroup.Parameters.AddWithValue("$attempt", group.Attempt);
            insertGroup.Parameters.AddWithValue("$failureCode", (object?)group.FailureCode ?? DBNull.Value);
            insertGroup.Parameters.AddWithValue("$createdAt", FormatTimestamp(NormalizeUtc(group.CreatedAtUtc)));
            insertGroup.Parameters.AddWithValue("$updatedAt", FormatTimestamp(NormalizeUtc(group.UpdatedAtUtc)));
            await insertGroup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (Guid requestId in request.SelectedTraceRequestIds)
        {
            if (!await TraceExistsAsync(connection, (SqliteTransaction)transaction, requestId, request.Profile, cancellationToken).ConfigureAwait(false))
                throw new KeyNotFoundException("A selected trace no longer exists.");

            SparkyReviewStatus? previous = await ReadTraceReviewStatusAsync(connection, (SqliteTransaction)transaction, requestId, request.Profile, cancellationToken).ConfigureAwait(false);
            if ((previous ?? SparkyReviewStatus.New) != SparkyReviewStatus.New)
                throw new InvalidOperationException("Only New traces can be claimed by a new review run.");

            await using (var claim = connection.CreateCommand())
            {
                claim.Transaction = (SqliteTransaction)transaction;
                claim.CommandText = "INSERT INTO ReviewRunTrace (Environment, RunId, RequestId, IsActive, ClaimedAtUtc) VALUES ($environment, $runId, $requestId, 1, $claimedAtUtc);";
                claim.Parameters.AddWithValue("$environment", request.Profile.ToString());
                claim.Parameters.AddWithValue("$runId", request.RunId.ToString("D"));
                claim.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
                claim.Parameters.AddWithValue("$claimedAtUtc", FormatTimestamp(createdAt));
                try
                {
                    await claim.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
                {
                    throw new InvalidOperationException("A selected trace is already assigned to an active review run.", exception);
                }
            }

            await using (var status = connection.CreateCommand())
            {
                status.Transaction = (SqliteTransaction)transaction;
                status.CommandText = """
                    INSERT INTO TraceReviewStatus (Environment, RequestId, Status, UpdatedAtUtc, Note)
                    VALUES ($environment, $requestId, 'InReview', $updatedAtUtc, NULL)
                    ON CONFLICT(Environment, RequestId) DO UPDATE SET Status = 'InReview', UpdatedAtUtc = excluded.UpdatedAtUtc, Note = NULL;
                    """;
                status.Parameters.AddWithValue("$environment", request.Profile.ToString());
                status.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
                status.Parameters.AddWithValue("$updatedAtUtc", FormatTimestamp(createdAt));
                await status.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await InsertStatusAuditAsync(connection, (SqliteTransaction)transaction,
                new SparkyTraceReviewStatusAudit(Guid.NewGuid(), request.Profile, requestId, previous,
                    SparkyReviewStatus.InReview, request.Actor, "Assigned to review run.", request.RunId, createdAt),
                cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return run;
    }

    public async Task<SparkyReviewRun?> GetReviewRunAsync(
        Guid runId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile and run ID are required.");
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId, Status, FilterJson, SelectedTraceIdsJson, SourceRevisionId, SourceBundleVersion, TargetDevRevisionId, TargetDevBundleVersion, CompletedGroupCount, TotalGroupCount, FailureCode, CancelRequested, CreatedAtUtc, UpdatedAtUtc, StartedAtUtc, CompletedAtUtc FROM ReviewRun WHERE Environment = $environment AND RunId = $runId;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$runId", runId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadReviewRun(reader, profile) : null;
    }

    public async Task<IReadOnlyList<SparkyReviewRun>> GetReviewRunsAsync(
        SparkyApiProfile profile,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!IsReviewProfile(profile))
            throw new ArgumentException("A valid profile is required.", nameof(profile));
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId, Status, FilterJson, SelectedTraceIdsJson, SourceRevisionId, SourceBundleVersion, TargetDevRevisionId, TargetDevBundleVersion, CompletedGroupCount, TotalGroupCount, FailureCode, CancelRequested, CreatedAtUtc, UpdatedAtUtc, StartedAtUtc, CompletedAtUtc FROM ReviewRun WHERE Environment = $environment ORDER BY CreatedAtUtc DESC, RunId DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 100));
        var result = new List<SparkyReviewRun>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadReviewRun(reader, profile));
        return result;
    }

    public async Task UpdateReviewRunAsync(SparkyReviewRunUpdate update, CancellationToken cancellationToken = default)
    {
        if (update.RunId == Guid.Empty || !IsReviewProfile(update.Profile) || !Enum.IsDefined(update.Status) ||
            update.CompletedGroupCount < 0 || update.TotalGroupCount < update.CompletedGroupCount ||
            update.FailureCode is { Length: > 100 })
            throw new ArgumentException("The review run update is invalid.", nameof(update));

        DateTimeOffset updated = NormalizeUtc(update.UpdatedAtUtc ?? DateTimeOffset.UtcNow);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = """
            UPDATE ReviewRun SET Status = $status, CompletedGroupCount = $completed, TotalGroupCount = $total,
                FailureCode = $failure, CancelRequested = COALESCE($cancelRequested, CancelRequested),
                UpdatedAtUtc = $updated, StartedAtUtc = COALESCE($started, StartedAtUtc),
                CompletedAtUtc = COALESCE($completedAt, CompletedAtUtc)
            WHERE Environment = $environment AND RunId = $runId;
            """;
        command.Parameters.AddWithValue("$status", update.Status.ToString());
        command.Parameters.AddWithValue("$completed", update.CompletedGroupCount);
        command.Parameters.AddWithValue("$total", update.TotalGroupCount);
        command.Parameters.AddWithValue("$failure", (object?)update.FailureCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$cancelRequested", update.CancelRequested is null ? DBNull.Value : update.CancelRequested.Value ? 1 : 0);
        command.Parameters.AddWithValue("$updated", FormatTimestamp(updated));
        command.Parameters.AddWithValue("$started", update.StartedAtUtc is null ? DBNull.Value : FormatTimestamp(NormalizeUtc(update.StartedAtUtc.Value)));
        command.Parameters.AddWithValue("$completedAt", update.CompletedAtUtc is null ? DBNull.Value : FormatTimestamp(NormalizeUtc(update.CompletedAtUtc.Value)));
        command.Parameters.AddWithValue("$environment", update.Profile.ToString());
        command.Parameters.AddWithValue("$runId", update.RunId.ToString("D"));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new KeyNotFoundException("The review run does not exist.");

        if (update.Status is SparkyReviewRunStatus.Completed or SparkyReviewRunStatus.Cancelled or SparkyReviewRunStatus.Failed)
        {
            await using var release = connection.CreateCommand();
            release.Transaction = (SqliteTransaction)transaction;
            release.CommandText = "UPDATE ReviewRunTrace SET IsActive = 0 WHERE Environment = $environment AND RunId = $runId;";
            release.Parameters.AddWithValue("$environment", update.Profile.ToString());
            release.Parameters.AddWithValue("$runId", update.RunId.ToString("D"));
            await release.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RecoverInterruptedRunsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = "UPDATE ReviewRun SET Status = 'Interrupted', UpdatedAtUtc = $now WHERE Status = 'Running';";
        command.Parameters.AddWithValue("$now", FormatTimestamp(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await using (var groups = connection.CreateCommand())
        {
            groups.Transaction = (SqliteTransaction)transaction;
            groups.CommandText = "UPDATE ReviewGroup SET Status = 'Pending', FailureCode = NULL WHERE Status = 'Analyzing';";
            await groups.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveReviewGroupAsync(SparkyReviewGroup group, CancellationToken cancellationToken = default)
    {
        ValidateGroup(group);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ReviewGroup (Environment, RunId, GroupId, Signature, Status, TraceRequestIdsJson, DiagnosisJson, Attempt, FailureCode,
                SourceRevisionId, SourceBundleVersion, SourceVersionsCaptured, CreatedAtUtc, UpdatedAtUtc)
            VALUES ($environment, $runId, $groupId, $signature, $status, $traceIds, $diagnosis, $attempt, $failureCode,
                $sourceRevisionId, $sourceBundleVersion, $sourceVersionsCaptured, $createdAt, $updatedAt)
            ON CONFLICT(Environment, RunId, GroupId) DO UPDATE SET
                Signature = excluded.Signature, Status = excluded.Status, TraceRequestIdsJson = excluded.TraceRequestIdsJson,
                DiagnosisJson = excluded.DiagnosisJson, Attempt = excluded.Attempt, FailureCode = excluded.FailureCode,
                SourceRevisionId = excluded.SourceRevisionId, SourceBundleVersion = excluded.SourceBundleVersion,
                SourceVersionsCaptured = excluded.SourceVersionsCaptured,
                UpdatedAtUtc = excluded.UpdatedAtUtc
            WHERE excluded.Attempt >= ReviewGroup.Attempt;
            """;
        command.Parameters.AddWithValue("$environment", group.Profile.ToString());
        command.Parameters.AddWithValue("$runId", group.RunId.ToString("D"));
        command.Parameters.AddWithValue("$groupId", group.GroupId.ToString("D"));
        command.Parameters.AddWithValue("$signature", group.Signature);
        command.Parameters.AddWithValue("$status", group.Status);
        command.Parameters.AddWithValue("$traceIds", SerializeBounded(group.TraceRequestIds));
        command.Parameters.AddWithValue("$diagnosis", (object?)group.DiagnosisJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$attempt", group.Attempt);
        command.Parameters.AddWithValue("$failureCode", (object?)group.FailureCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$sourceRevisionId", (object?)group.SourceRevisionId ?? DBNull.Value);
        command.Parameters.AddWithValue("$sourceBundleVersion", (object?)group.SourceBundleVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("$sourceVersionsCaptured", group.SourceVersionsCaptured ? 1 : 0);
        command.Parameters.AddWithValue("$createdAt", FormatTimestamp(NormalizeUtc(group.CreatedAtUtc)));
        command.Parameters.AddWithValue("$updatedAt", FormatTimestamp(NormalizeUtc(group.UpdatedAtUtc)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SparkyReviewGroup>> GetReviewGroupsAsync(Guid runId, SparkyApiProfile profile, CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile and run ID are required.");
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT GroupId, Signature, Status, TraceRequestIdsJson, DiagnosisJson, Attempt, CreatedAtUtc, UpdatedAtUtc, FailureCode, SourceRevisionId, SourceBundleVersion, SourceVersionsCaptured FROM ReviewGroup WHERE Environment = $environment AND RunId = $runId ORDER BY CreatedAtUtc, GroupId;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$runId", runId.ToString("D"));
        var groups = new List<SparkyReviewGroup>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            groups.Add(new SparkyReviewGroup(Guid.Parse(reader.GetString(0)), runId, profile, reader.GetString(1),
                reader.GetString(2), DeserializeBounded<Guid[]>(reader.GetString(3)), ReadNullableString(reader, 4),
                reader.GetInt32(5), ParseReviewTimestamp(reader.GetString(6)), ParseReviewTimestamp(reader.GetString(7)), ReadNullableString(reader, 8),
                ReadNullableString(reader, 9), ReadNullableString(reader, 10), reader.GetInt64(11) != 0));
        }
        return groups;
    }

    public async Task SaveReviewCandidateAsync(SparkyReviewCandidate candidate, CancellationToken cancellationToken = default)
    {
        ValidateCandidate(candidate);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ReviewCandidate (Environment, RunId, GroupId, CandidateId, Status, PatchJson, ProvenanceJson, ExpectationsJson,
                OperatorDecision, OperatorReason, ReplayId, ExpectationsReviewed, CreatedAtUtc, UpdatedAtUtc)
            VALUES ($environment, $runId, $groupId, $candidateId, $status, $patch, $provenance, $expectations,
                $decision, $reason, $replayId, $expectationsReviewed, $createdAt, $updatedAt)
            ON CONFLICT(Environment, RunId, GroupId, CandidateId) DO UPDATE SET Status = excluded.Status,
                PatchJson = excluded.PatchJson, ProvenanceJson = excluded.ProvenanceJson, ExpectationsJson = excluded.ExpectationsJson,
                OperatorDecision = excluded.OperatorDecision, OperatorReason = excluded.OperatorReason,
                ReplayId = excluded.ReplayId, ExpectationsReviewed = excluded.ExpectationsReviewed, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        command.Parameters.AddWithValue("$environment", candidate.Profile.ToString());
        command.Parameters.AddWithValue("$runId", candidate.RunId.ToString("D"));
        command.Parameters.AddWithValue("$groupId", candidate.GroupId.ToString("D"));
        command.Parameters.AddWithValue("$candidateId", candidate.CandidateId.ToString("D"));
        command.Parameters.AddWithValue("$status", candidate.Status.ToString());
        command.Parameters.AddWithValue("$patch", candidate.PatchJson);
        command.Parameters.AddWithValue("$provenance", candidate.ProvenanceJson);
        command.Parameters.AddWithValue("$expectations", (object?)candidate.ExpectationsJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$decision", (object?)candidate.OperatorDecision ?? DBNull.Value);
        command.Parameters.AddWithValue("$reason", (object?)candidate.OperatorReason ?? DBNull.Value);
        command.Parameters.AddWithValue("$replayId", candidate.ReplayId is null ? DBNull.Value : candidate.ReplayId.Value.ToString("D"));
        command.Parameters.AddWithValue("$expectationsReviewed", candidate.ExpectationsReviewed ? 1 : 0);
        command.Parameters.AddWithValue("$createdAt", FormatTimestamp(NormalizeUtc(candidate.CreatedAtUtc)));
        command.Parameters.AddWithValue("$updatedAt", FormatTimestamp(NormalizeUtc(candidate.UpdatedAtUtc)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SparkyReviewCandidate>> GetReviewCandidatesAsync(Guid runId, Guid groupId, SparkyApiProfile profile, CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty || groupId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile, run ID, and group ID are required.");
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CandidateId, Status, PatchJson, ProvenanceJson, ExpectationsJson, OperatorDecision, OperatorReason, ReplayId, CreatedAtUtc, UpdatedAtUtc, ExpectationsReviewed FROM ReviewCandidate WHERE Environment = $environment AND RunId = $runId AND GroupId = $groupId ORDER BY CreatedAtUtc, CandidateId;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$runId", runId.ToString("D"));
        command.Parameters.AddWithValue("$groupId", groupId.ToString("D"));
        var candidates = new List<SparkyReviewCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            candidates.Add(new SparkyReviewCandidate(Guid.Parse(reader.GetString(0)), runId, groupId, profile,
                Enum.Parse<SparkyReviewCandidateStatus>(reader.GetString(1), false), reader.GetString(2), reader.GetString(3),
                ReadNullableString(reader, 4), ReadNullableString(reader, 5), ReadNullableString(reader, 6), ReadNullableGuid(reader, 7),
                ParseReviewTimestamp(reader.GetString(8)), ParseReviewTimestamp(reader.GetString(9)), reader.GetInt32(10) != 0));
        }
        return candidates;
    }

    public async Task DeleteReviewCandidatesAsync(
        Guid runId,
        Guid groupId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty || groupId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile, run ID, and group ID are required.");
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ReviewCandidate WHERE Environment = $environment AND RunId = $runId AND GroupId = $groupId;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$runId", runId.ToString("D"));
        command.Parameters.AddWithValue("$groupId", groupId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SparkyGoldenEvaluationRevision> MarkEvaluationGoldenAsync(
        Guid exampleId,
        SparkyApiProfile profile,
        string reason,
        string actor = "local-admin",
        CancellationToken cancellationToken = default)
    {
        ValidateGoldenRequest(exampleId, profile, reason, actor);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await EvaluationExistsAsync(connection, (SqliteTransaction)transaction, exampleId, profile, cancellationToken).ConfigureAwait(false))
            throw new KeyNotFoundException("The evaluation example does not exist.");
        SparkyGoldenEvaluationRevision? existing = await ReadCurrentGoldenByExampleAsync(connection, (SqliteTransaction)transaction, exampleId, profile, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return existing;
        }

        var revision = new SparkyGoldenEvaluationRevision(Guid.NewGuid(), 1, profile, exampleId, null, true,
            "Marked", actor, reason, DateTimeOffset.UtcNow);
        await InsertGoldenRevisionAsync(connection, (SqliteTransaction)transaction, revision, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return revision;
    }

    public async Task<SparkyGoldenEvaluationRevision> CreateGoldenSuccessorAsync(
        Guid previousExampleId,
        SparkyApiProfile profile,
        SparkyGoldenExpectation expectation,
        string reason,
        string actor = "local-admin",
        CancellationToken cancellationToken = default)
    {
        ValidateGoldenRequest(previousExampleId, profile, reason, actor);
        if (expectation is null || expectation.ExpectedProperties is null ||
            !SparkyEvaluationValidator.TryValidate(new SparkyEvaluationExampleRequest(Guid.NewGuid(), expectation.ExpectedIntent, expectation.ExpectedProperties, expectation.Turns, expectation.Note), out _))
            throw new ArgumentException("The replacement golden expectations are invalid.", nameof(expectation));

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SparkyGoldenEvaluationRevision? current = await ReadCurrentGoldenByExampleAsync(connection, (SqliteTransaction)transaction, previousExampleId, profile, cancellationToken).ConfigureAwait(false);
        if (current is null)
            throw new InvalidOperationException("The example is not the current golden revision.");
        var source = await ReadEvaluationSourceAsync(connection, (SqliteTransaction)transaction, previousExampleId, profile, cancellationToken).ConfigureAwait(false);
        if (source is null)
            throw new KeyNotFoundException("The evaluation example does not exist.");

        IReadOnlyList<SparkyEvaluationTurn> turns = expectation.Turns ?? SparkyEvaluationValidator.FromLegacy(source.Value.Question,
            expectation.ExpectedIntent, expectation.ExpectedProperties);
        var replacement = new SparkyEvaluationExample(Guid.NewGuid(), source.Value.RequestId, turns[0].Question,
            turns[0].ExpectedIntent ?? expectation.ExpectedIntent, turns[0].ExpectedProperties ?? expectation.ExpectedProperties,
            DateTimeOffset.UtcNow, turns, expectation.Note);
        await InsertEvaluationExampleAsync(connection, (SqliteTransaction)transaction, replacement, profile, cancellationToken).ConfigureAwait(false);

        await using (var retire = connection.CreateCommand())
        {
            retire.Transaction = (SqliteTransaction)transaction;
            retire.CommandText = "UPDATE GoldenEvaluationRevision SET IsCurrent = 0 WHERE Environment = $environment AND GoldenId = $goldenId AND IsCurrent = 1;";
            retire.Parameters.AddWithValue("$environment", profile.ToString());
            retire.Parameters.AddWithValue("$goldenId", current.GoldenId.ToString("D"));
            await retire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        var revision = new SparkyGoldenEvaluationRevision(current.GoldenId, current.RevisionNumber + 1, profile,
            replacement.ExampleId, previousExampleId, true, "Revised", actor, reason, DateTimeOffset.UtcNow);
        await InsertGoldenRevisionAsync(connection, (SqliteTransaction)transaction, revision, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return revision;
    }

    public async Task<bool> UnmarkEvaluationGoldenAsync(
        Guid exampleId,
        SparkyApiProfile profile,
        string reason,
        string actor = "local-admin",
        CancellationToken cancellationToken = default)
    {
        ValidateGoldenRequest(exampleId, profile, reason, actor);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        SparkyGoldenEvaluationRevision? current = await ReadCurrentGoldenByExampleAsync(connection, (SqliteTransaction)transaction, exampleId, profile, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }
        await using (var retire = connection.CreateCommand())
        {
            retire.Transaction = (SqliteTransaction)transaction;
            retire.CommandText = "UPDATE GoldenEvaluationRevision SET IsCurrent = 0 WHERE Environment = $environment AND GoldenId = $goldenId AND IsCurrent = 1;";
            retire.Parameters.AddWithValue("$environment", profile.ToString());
            retire.Parameters.AddWithValue("$goldenId", current.GoldenId.ToString("D"));
            await retire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        var unmarked = current with
        {
            RevisionNumber = current.RevisionNumber + 1,
            PreviousExampleId = exampleId,
            IsCurrent = false,
            Action = "Unmarked",
            Actor = actor,
            Reason = reason,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        await InsertGoldenRevisionAsync(connection, (SqliteTransaction)transaction, unmarked, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<SparkyGoldenEvaluationRevision>> GetGoldenRevisionHistoryAsync(
        Guid goldenId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (goldenId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile and golden ID are required.");
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RevisionNumber, ExampleId, PreviousExampleId, IsCurrent, Action, Actor, Reason, CreatedAtUtc FROM GoldenEvaluationRevision WHERE Environment = $environment AND GoldenId = $goldenId ORDER BY RevisionNumber;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$goldenId", goldenId.ToString("D"));
        var history = new List<SparkyGoldenEvaluationRevision>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            history.Add(new SparkyGoldenEvaluationRevision(goldenId, reader.GetInt32(0), profile,
                Guid.Parse(reader.GetString(1)), ReadNullableGuid(reader, 2), reader.GetInt64(3) != 0,
                reader.GetString(4), reader.GetString(5), ReadNullableString(reader, 6), ParseReviewTimestamp(reader.GetString(7))));
        }
        return history;
    }

    public async Task<IReadOnlyList<SparkyGoldenEvaluationRevision>> GetGoldenRevisionHistoryForExampleAsync(
        Guid exampleId,
        SparkyApiProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (exampleId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile and evaluation example ID are required.");

        Guid? goldenId;
        await using (var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT GoldenId FROM GoldenEvaluationRevision WHERE Environment = $environment AND ExampleId = $exampleId ORDER BY RevisionNumber DESC LIMIT 1;";
            command.Parameters.AddWithValue("$environment", profile.ToString());
            command.Parameters.AddWithValue("$exampleId", exampleId.ToString("D"));
            string? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            goldenId = value is null ? null : Guid.Parse(value);
        }

        return goldenId is null
            ? []
            : await GetGoldenRevisionHistoryAsync(goldenId.Value, profile, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SparkyReviewStatus?> ReadTraceReviewStatusAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid requestId, SparkyApiProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Status FROM TraceReviewStatus WHERE Environment = $environment AND RequestId = $requestId;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
        string? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return value is null ? null : Enum.Parse<SparkyReviewStatus>(value, false);
    }

    private static async Task<bool> TraceExistsAsync(SqliteConnection connection, SqliteTransaction transaction, Guid requestId,
        SparkyApiProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM Trace WHERE Environment = $environment AND RequestId = $requestId LIMIT 1;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task InsertStatusAuditAsync(SqliteConnection connection, SqliteTransaction transaction,
        SparkyTraceReviewStatusAudit audit, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO TraceReviewStatusAudit (AuditId, Environment, RequestId, PreviousStatus, Status, Actor, Note, ReviewRunId, ChangedAtUtc) VALUES ($auditId, $environment, $requestId, $previous, $status, $actor, $note, $runId, $changedAt);";
        command.Parameters.AddWithValue("$auditId", audit.AuditId.ToString("D"));
        command.Parameters.AddWithValue("$environment", audit.Profile.ToString());
        command.Parameters.AddWithValue("$requestId", audit.RequestId.ToString("D"));
        command.Parameters.AddWithValue("$previous", audit.PreviousStatus?.ToString() is { } previous ? previous : DBNull.Value);
        command.Parameters.AddWithValue("$status", audit.Status.ToString());
        command.Parameters.AddWithValue("$actor", audit.Actor);
        command.Parameters.AddWithValue("$note", (object?)audit.Note ?? DBNull.Value);
        command.Parameters.AddWithValue("$runId", audit.ReviewRunId is null ? DBNull.Value : audit.ReviewRunId.Value.ToString("D"));
        command.Parameters.AddWithValue("$changedAt", FormatTimestamp(audit.ChangedAtUtc));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void BindTraceStatus(SqliteCommand command, SparkyApiProfile profile, Guid requestId,
        SparkyReviewStatus status, DateTimeOffset updatedAt, string? note)
    {
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$requestId", requestId.ToString("D"));
        command.Parameters.AddWithValue("$status", status.ToString());
        command.Parameters.AddWithValue("$updatedAtUtc", FormatTimestamp(updatedAt));
        command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
    }

    private static SparkyReviewRun ReadReviewRun(SqliteDataReader reader, SparkyApiProfile profile) => new(
        Guid.Parse(reader.GetString(0)), profile, Enum.Parse<SparkyReviewRunStatus>(reader.GetString(1), false),
        DeserializeBounded<SparkyTraceReviewFilter>(reader.GetString(2)), DeserializeBounded<Guid[]>(reader.GetString(3)),
        ReadNullableString(reader, 4), ReadNullableString(reader, 5), ReadNullableString(reader, 6), ReadNullableString(reader, 7),
        reader.GetInt32(8), reader.GetInt32(9), ReadNullableString(reader, 10), reader.GetInt64(11) != 0,
        ParseReviewTimestamp(reader.GetString(12)), ParseReviewTimestamp(reader.GetString(13)),
        reader.IsDBNull(14) ? null : ParseReviewTimestamp(reader.GetString(14)),
        reader.IsDBNull(15) ? null : ParseReviewTimestamp(reader.GetString(15)));

    private async Task<SparkyGoldenEvaluationRevision?> ReadCurrentGoldenByExampleAsync(SqliteConnection connection,
        SqliteTransaction transaction, Guid exampleId, SparkyApiProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT GoldenId, RevisionNumber, PreviousExampleId, Action, Actor, Reason, CreatedAtUtc FROM GoldenEvaluationRevision WHERE Environment = $environment AND ExampleId = $exampleId AND IsCurrent = 1 AND Action IN ('Marked', 'Revised') LIMIT 1;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$exampleId", exampleId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new SparkyGoldenEvaluationRevision(Guid.Parse(reader.GetString(0)), reader.GetInt32(1), profile,
            exampleId, ReadNullableGuid(reader, 2), true, reader.GetString(3), reader.GetString(4),
            ReadNullableString(reader, 5), ParseReviewTimestamp(reader.GetString(6)));
    }

    private static async Task InsertGoldenRevisionAsync(SqliteConnection connection, SqliteTransaction transaction,
        SparkyGoldenEvaluationRevision revision, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO GoldenEvaluationRevision (Environment, GoldenId, RevisionNumber, ExampleId, PreviousExampleId, IsCurrent, Action, Actor, Reason, CreatedAtUtc) VALUES ($environment, $goldenId, $revision, $exampleId, $previousExampleId, $isCurrent, $action, $actor, $reason, $createdAt);";
        command.Parameters.AddWithValue("$environment", revision.Profile.ToString());
        command.Parameters.AddWithValue("$goldenId", revision.GoldenId.ToString("D"));
        command.Parameters.AddWithValue("$revision", revision.RevisionNumber);
        command.Parameters.AddWithValue("$exampleId", revision.ExampleId.ToString("D"));
        command.Parameters.AddWithValue("$previousExampleId", revision.PreviousExampleId is null ? DBNull.Value : revision.PreviousExampleId.Value.ToString("D"));
        command.Parameters.AddWithValue("$isCurrent", revision.IsCurrent ? 1 : 0);
        command.Parameters.AddWithValue("$action", revision.Action);
        command.Parameters.AddWithValue("$actor", revision.Actor);
        command.Parameters.AddWithValue("$reason", (object?)revision.Reason ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdAt", FormatTimestamp(revision.CreatedAtUtc));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> EvaluationExistsAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid exampleId, SparkyApiProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM EvaluationExample WHERE Environment = $environment AND ExampleId = $exampleId AND Question IS NOT NULL;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$exampleId", exampleId.ToString("D"));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<(Guid RequestId, string Question)?> ReadEvaluationSourceAsync(SqliteConnection connection,
        SqliteTransaction transaction, Guid exampleId, SparkyApiProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT RequestId, Question FROM EvaluationExample WHERE Environment = $environment AND ExampleId = $exampleId AND Question IS NOT NULL;";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$exampleId", exampleId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (Guid.Parse(reader.GetString(0)), reader.GetString(1))
            : null;
    }

    private static async Task InsertEvaluationExampleAsync(SqliteConnection connection, SqliteTransaction transaction,
        SparkyEvaluationExample example, SparkyApiProfile profile, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO EvaluationExample (Environment, ExampleId, RequestId, Question, ExpectedIntent, ExpectedPropertiesJson, CreatedAtUtc, TurnsJson, Note) VALUES ($environment, $exampleId, $requestId, $question, $expectedIntent, $properties, $createdAt, $turns, $note);";
        command.Parameters.AddWithValue("$environment", profile.ToString());
        command.Parameters.AddWithValue("$exampleId", example.ExampleId.ToString("D"));
        command.Parameters.AddWithValue("$requestId", example.RequestId.ToString("D"));
        command.Parameters.AddWithValue("$question", example.Question);
        command.Parameters.AddWithValue("$expectedIntent", (object?)example.ExpectedIntent ?? DBNull.Value);
        command.Parameters.AddWithValue("$properties", JsonSerializer.Serialize(example.ExpectedProperties, JsonOptions));
        command.Parameters.AddWithValue("$createdAt", FormatTimestamp(example.CreatedAtUtc));
        command.Parameters.AddWithValue("$turns", JsonSerializer.Serialize(example.Turns, JsonOptions));
        command.Parameters.AddWithValue("$note", (object?)example.Note ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateFilter(SparkyTraceReviewFilter filter)
    {
        if (filter is null || !IsReviewProfile(filter.Profile) || filter.MaximumTraceCount is < 1 or > MaximumReviewTraces ||
            filter.FromUtc is { Offset: var fromOffset } && fromOffset != TimeSpan.Zero ||
            filter.ToUtc is { Offset: var toOffset } && toOffset != TimeSpan.Zero || filter.FromUtc > filter.ToUtc ||
            filter.Source is { Length: > 32 } || filter.Outcome is { Length: > 64 } ||
            filter.FeedbackLabels is { Count: > 20 } || filter.ReviewStatuses is { Count: > 4 } ||
            filter.ReviewStatuses?.Any(status => !Enum.IsDefined(status)) == true ||
            filter.FeedbackLabels?.Any(label => !SparkyTraceEventValidator.IsAllowedFeedbackLabel(label)) == true)
            throw new ArgumentException("The trace review filter is invalid.", nameof(filter));
    }

    private static void ValidateRunRequest(SparkyReviewRunCreateRequest request)
    {
        if (request.RunId == Guid.Empty || !IsReviewProfile(request.Profile) || request.Filter.Profile != request.Profile ||
            request.SelectedTraceRequestIds is null || request.SelectedTraceRequestIds.Count is < 1 or > MaximumReviewTraces ||
            request.SelectedTraceRequestIds.Any(id => id == Guid.Empty) || request.SelectedTraceRequestIds.Distinct().Count() != request.SelectedTraceRequestIds.Count ||
            request.SelectedTraceRequestIds.Count > request.Filter.MaximumTraceCount)
            throw new ArgumentException("The review run request is invalid.", nameof(request));
        ValidateFilter(request.Filter);
        ValidateAuditActorAndNote(request.Actor, null);
    }

    private static void ValidateGroup(SparkyReviewGroup group)
    {
        if (group.GroupId == Guid.Empty || group.RunId == Guid.Empty || !IsReviewProfile(group.Profile) ||
            string.IsNullOrWhiteSpace(group.Signature) || group.Signature.Length > 300 ||
            string.IsNullOrWhiteSpace(group.Status) || group.Status.Length > 40 ||
            group.TraceRequestIds is null || group.TraceRequestIds.Count is < 1 or > MaximumReviewTraces ||
            group.TraceRequestIds.Any(id => id == Guid.Empty) || group.TraceRequestIds.Distinct().Count() != group.TraceRequestIds.Count ||
            group.Attempt < 1 || group.DiagnosisJson is { Length: > MaximumReviewJsonCharacters } || group.FailureCode is { Length: > 100 })
            throw new ArgumentException("The review group is invalid or exceeds storage limits.", nameof(group));
    }

    private static void ValidateCandidate(SparkyReviewCandidate candidate)
    {
        if (candidate.CandidateId == Guid.Empty || candidate.RunId == Guid.Empty || candidate.GroupId == Guid.Empty ||
            !IsReviewProfile(candidate.Profile) || !Enum.IsDefined(candidate.Status) ||
            candidate.PatchJson is null or { Length: 0 or > MaximumReviewJsonCharacters } ||
            candidate.ProvenanceJson is null or { Length: 0 or > MaximumReviewJsonCharacters } ||
            candidate.ExpectationsJson is { Length: > MaximumReviewJsonCharacters } ||
            candidate.OperatorDecision is { Length: > 40 } || candidate.OperatorReason is { Length: > MaximumReviewNoteCharacters })
            throw new ArgumentException("The review candidate is invalid or exceeds storage limits.", nameof(candidate));
    }

    private static void ValidateGoldenRequest(Guid exampleId, SparkyApiProfile profile, string reason, string actor)
    {
        if (exampleId == Guid.Empty || !IsReviewProfile(profile) || string.IsNullOrWhiteSpace(reason) || reason.Length > MaximumReviewNoteCharacters)
            throw new ArgumentException("A valid example, profile, and bounded audit reason are required.");
        ValidateAuditActorAndNote(actor, reason);
    }

    private static void ValidateAuditActorAndNote(string actor, string? note)
    {
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 80 || note is { Length: > MaximumReviewNoteCharacters })
            throw new ArgumentException("The actor or note is invalid.");
    }

    private static void ValidateTraceKey(Guid requestId, SparkyApiProfile profile)
    {
        if (requestId == Guid.Empty || !IsReviewProfile(profile))
            throw new ArgumentException("A valid profile and trace request ID are required.");
    }

    private static bool IsReviewProfile(SparkyApiProfile profile) => profile is SparkyApiProfile.Dev or SparkyApiProfile.Live;

    private static DateTimeOffset NormalizeUtc(DateTimeOffset value) => value.ToUniversalTime();

    private static DateTimeOffset ParseReviewTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static Guid? ReadNullableGuid(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Guid.Parse(reader.GetString(ordinal));

    private static string SerializeBounded<T>(T value)
    {
        string json = JsonSerializer.Serialize(value, ReviewJsonOptions);
        if (json.Length > MaximumReviewJsonCharacters)
            throw new ArgumentException("Review data exceeds the storage limit.");
        return json;
    }

    private static T DeserializeBounded<T>(string json)
    {
        if (json.Length > MaximumReviewJsonCharacters)
            throw new InvalidDataException("Stored review data exceeds the storage limit.");
        return JsonSerializer.Deserialize<T>(json, ReviewJsonOptions)
            ?? throw new InvalidDataException("Stored review data is invalid.");
    }

    private static string BuildStatusPredicate(IReadOnlyList<SparkyReviewStatus>? statuses, out string[] parameters)
    {
        parameters = statuses?.Distinct().Select((_, index) => $"$reviewStatus{index}").ToArray() ?? [];
        if (statuses is null || statuses.Count == 0)
            return string.Empty;
        return $"AND ReviewStatus IN ({string.Join(", ", parameters)})";
    }

    private static string BuildLabelPredicate(IReadOnlyList<string>? labels, out string[] parameters)
    {
        parameters = labels?.Distinct(StringComparer.Ordinal).Select((_, index) => $"$feedbackLabel{index}").ToArray() ?? [];
        if (labels is null || labels.Count == 0)
            return string.Empty;
        return $"AND EXISTS (SELECT 1 FROM Feedback f WHERE f.Environment = t.Environment AND f.RequestId = t.RequestId AND f.Label IN ({string.Join(", ", parameters)}))";
    }

    private static void BindReviewFilter(SqliteCommand command, SparkyTraceReviewFilter filter,
        IReadOnlyList<string> statusParameters, IReadOnlyList<string> labelParameters)
    {
        command.Parameters.AddWithValue("$environment", filter.Profile.ToString());
        command.Parameters.AddWithValue("$fromUtc", filter.FromUtc is null ? DBNull.Value : FormatTimestamp(filter.FromUtc.Value));
        command.Parameters.AddWithValue("$toUtc", filter.ToUtc is null ? DBNull.Value : FormatTimestamp(filter.ToUtc.Value));
        command.Parameters.AddWithValue("$source", (object?)filter.Source ?? DBNull.Value);
        command.Parameters.AddWithValue("$outcome", (object?)filter.Outcome ?? DBNull.Value);
        foreach ((SparkyReviewStatus status, int index) in (filter.ReviewStatuses ?? []).Distinct().Select((status, index) => (status, index)))
            command.Parameters.AddWithValue(statusParameters[index], status.ToString());
        foreach ((string label, int index) in (filter.FeedbackLabels ?? []).Distinct(StringComparer.Ordinal).Select((label, index) => (label, index)))
            command.Parameters.AddWithValue(labelParameters[index], label);
    }
}
