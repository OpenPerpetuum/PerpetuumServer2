using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceReviewEndpointTests
{
    private const string AdminToken = "sparky-review-admin-token-at-least-32-characters";
    private const string DevToken = "sparky-review-dev-token-at-least-32-characters";
    private const string LiveToken = "sparky-review-live-token-at-least-32-characters";

    [Fact]
    public async Task Review_preview_status_and_trace_filter_are_admin_only_and_validated()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await TestServer.CreateAsync(cancellationToken);
        Guid requestId = Guid.NewGuid();
        await server.TraceStore.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), requestId, "Discord", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer."), SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        Guid metadataOnlyRequestId = Guid.NewGuid();
        await server.TraceStore.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), metadataOnlyRequestId, "AI", "retrieval", "not_found", DateTimeOffset.UtcNow,
            ResolverOutcome: "not_found"), SparkyApiProfile.Dev, captureContent: false, cancellationToken);

        using var noToken = await server.Client.GetAsync("admin/api/health", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);

        using var invalidDate = await server.SendJsonAsync(HttpMethod.Post, "admin/api/reviews/preview",
            AdminToken, """{"profile":"Dev","fromUtc":"2026-10-18T00:00:00Z","toUtc":"2026-10-17T00:00:00Z"}""");
        Assert.Equal(HttpStatusCode.BadRequest, invalidDate.StatusCode);

        using var preview = await server.SendJsonAsync(HttpMethod.Post, "admin/api/reviews/preview", AdminToken,
            """{"profile":"Dev","maximumTraceCount":10,"reviewStatuses":["New"]}""");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        string previewBody = await preview.Content.ReadAsStringAsync(cancellationToken);
        using (var json = JsonDocument.Parse(previewBody))
        {
            Assert.Equal(2, json.RootElement.GetProperty("matchedCount").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("capturedContentCount").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("metadataOnlyCount").GetInt32());
            Assert.All(json.RootElement.GetProperty("traces").EnumerateArray(), trace =>
                Assert.True(trace.GetProperty("reviewStatus").GetString() == "New", previewBody));
            JsonElement metadataOnly = json.RootElement.GetProperty("traces").EnumerateArray()
                .Single(trace => trace.GetProperty("requestId").GetGuid() == metadataOnlyRequestId);
            Assert.False(metadataOnly.GetProperty("contentAvailable").GetBoolean());
            Assert.True(metadataOnly.GetProperty("question").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);
        }

        using var changed = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/traces/{requestId}/review-status?environment=Dev", AdminToken,
            """{"status":"Resolved","note":"operator confirmed"}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using (var changedJson = JsonDocument.Parse(await changed.Content.ReadAsStringAsync(cancellationToken)))
        {
            Assert.Equal(JsonValueKind.Null, changedJson.RootElement.GetProperty("previousStatus").ValueKind);
            Assert.Equal("Resolved", changedJson.RootElement.GetProperty("status").GetString());
        }

        using var wrongProfile = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/traces/{requestId}/review-status?environment=Live", AdminToken,
            """{"status":"Deferred"}""");
        Assert.Equal(HttpStatusCode.NotFound, wrongProfile.StatusCode);

        using var resolved = await server.ClientWithToken(AdminToken).GetAsync(
            "admin/api/traces?environment=Dev&reviewStatus=Resolved", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Contains("Resolved", await resolved.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);

        using var badStatus = await server.ClientWithToken(AdminToken).GetAsync(
            "admin/api/traces?environment=Dev&reviewStatus=Unknown", cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);
    }

    [Fact]
    public async Task Golden_case_promote_and_successor_are_audited_and_immutable()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await TestServer.CreateAsync(cancellationToken);
        Guid requestId = Guid.NewGuid();
        await server.TraceStore.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), requestId, "Discord", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer."), SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        using var created = await server.SendJsonAsync(HttpMethod.Post,
            "admin/api/evaluations?environment=Dev", AdminToken,
            $$"""{"requestId":"{{requestId}}","expectedIntent":"MechanicsLore","expectedProperties":["entity:Theseus"]}""");
        Assert.True(created.StatusCode == HttpStatusCode.Created,
            $"Expected created, got {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync(cancellationToken)}");
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken));
        Guid exampleId = createdJson.RootElement.GetProperty("exampleId").GetGuid();

        using var noReason = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/evaluations/{exampleId}/golden?environment=Dev", AdminToken, "{}");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        using var marked = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/evaluations/{exampleId}/golden?environment=Dev", AdminToken,
            """{"reason":"Reviewed baseline"}""");
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        using var markedJson = JsonDocument.Parse(await marked.Content.ReadAsStringAsync(cancellationToken));
        string goldenId = markedJson.RootElement.GetProperty("goldenId").GetString()!;

        using var successor = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/evaluations/{exampleId}/golden-revisions?environment=Dev", AdminToken,
            """{"reason":"Clarified evidence","expectation":{"expectedIntent":"MechanicsLore","expectedProperties":["entity:Theseus","source:archer-and-weasel"],"note":"Updated reviewed expectation"}}""");
        Assert.Equal(HttpStatusCode.Created, successor.StatusCode);
        using var successorJson = JsonDocument.Parse(await successor.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(goldenId, successorJson.RootElement.GetProperty("goldenId").GetString());
        Assert.Equal(2, successorJson.RootElement.GetProperty("revisionNumber").GetInt32());
        Guid successorExampleId = successorJson.RootElement.GetProperty("exampleId").GetGuid();

        using var evaluations = await server.ClientWithToken(AdminToken).GetAsync(
            "admin/api/evaluations?environment=Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, evaluations.StatusCode);
        using var evaluationsJson = JsonDocument.Parse(await evaluations.Content.ReadAsStringAsync(cancellationToken));
        Assert.False(evaluationsJson.RootElement.EnumerateArray()
            .Single(example => example.GetProperty("exampleId").GetGuid() == exampleId).GetProperty("isGolden").GetBoolean());
        Assert.True(evaluationsJson.RootElement.EnumerateArray()
            .Single(example => example.GetProperty("isGolden").GetBoolean()).GetProperty("isGolden").GetBoolean());

        using var history = await server.ClientWithToken(AdminToken).GetAsync(
            $"admin/api/evaluations/{exampleId}/golden-history?environment=Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var historyJson = JsonDocument.Parse(await history.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, historyJson.RootElement.GetArrayLength());

        using var unmarked = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/evaluations/{successorExampleId}/golden/unmark?environment=Dev", AdminToken,
            """{"reason":"No longer a baseline"}""");
        Assert.Equal(HttpStatusCode.OK, unmarked.StatusCode);

        using var historyAfterUnmark = await server.ClientWithToken(AdminToken).GetAsync(
            $"admin/api/evaluations/{exampleId}/golden-history?environment=Dev", cancellationToken);
        using var historyAfterUnmarkJson = JsonDocument.Parse(await historyAfterUnmark.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(3, historyAfterUnmarkJson.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Review_run_lifecycle_supports_admin_start_membership_edit_and_cancel()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await TestServer.CreateAsync(cancellationToken);
        var first = new SparkyTraceEvent(Guid.NewGuid(), Guid.NewGuid(), "AI", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Theseus?", Answer: "A recorded answer.", EffectiveIntent: "MechanicsLore", EffectiveFocus: "Question",
            ResolverCategory: "lore", ResolverOutcome: "not_found", SelectedSourceIds: ["lore-archer"]);
        var second = first with { EventId = Guid.NewGuid(), RequestId = Guid.NewGuid() };
        await server.TraceStore.AppendBatchAsync([first, second], SparkyApiProfile.Dev, true, cancellationToken);

        using var noToken = await server.Client.GetAsync("admin/api/reviews?environment=Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        using var started = await server.SendJsonAsync(HttpMethod.Post, "admin/api/reviews", AdminToken,
            $$"""{"filter":{"profile":"Dev","maximumTraceCount":20},"selectedTraceRequestIds":["{{first.RequestId}}","{{second.RequestId}}"]}""");
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        using JsonDocument startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
        Guid runId = startedJson.RootElement.GetProperty("run").GetProperty("runId").GetGuid();
        Assert.Single(startedJson.RootElement.GetProperty("groups").EnumerateArray());

        using var membership = await server.SendJsonAsync(HttpMethod.Put,
            $"admin/api/reviews/{runId}/groups/membership?environment=Dev", AdminToken,
            $$"""{"groups":[["{{first.RequestId}}"],["{{second.RequestId}}"]]}""");
        Assert.Equal(HttpStatusCode.OK, membership.StatusCode);
        using JsonDocument membershipJson = JsonDocument.Parse(await membership.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, membershipJson.RootElement.GetProperty("run").GetProperty("totalGroupCount").GetInt32());
        Assert.Equal(3, membershipJson.RootElement.GetProperty("groups").GetArrayLength());
        Assert.Contains(membershipJson.RootElement.GetProperty("groups").EnumerateArray(), group =>
            group.GetProperty("status").GetString() == "Superseded");

        Guid activeGroupId = membershipJson.RootElement.GetProperty("groups").EnumerateArray()
            .First(group => group.GetProperty("status").GetString() != "Superseded" &&
                group.GetProperty("traceRequestIds").EnumerateArray().Any(id => id.GetGuid() == first.RequestId))
            .GetProperty("groupId").GetGuid();
        var candidate = new SparkyReviewCandidate(Guid.NewGuid(), runId, activeGroupId, SparkyApiProfile.Dev,
            SparkyReviewCandidateStatus.NeedsExpectations,
            """{"type":"route_alias","alias":{"phrase":"stats robot","intent":"StructuredRobot","priority":5,"languageId":0}}""",
            """{"sourceProfile":"Dev","confidence":"High","evidenceReferences":[],"rationale":"Based on the captured question."}""",
            null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await server.TraceStore.SaveReviewCandidateAsync(candidate, cancellationToken);

        using var listed = await server.ClientWithToken(AdminToken).GetAsync(
            $"admin/api/reviews/{runId}/groups/{activeGroupId}/candidates?environment=Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using (JsonDocument listedJson = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(cancellationToken)))
            Assert.Equal(candidate.CandidateId, Assert.Single(listedJson.RootElement.EnumerateArray()).GetProperty("candidateId").GetGuid());

        using var acceptedEarly = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/groups/{activeGroupId}/candidates/{candidate.CandidateId}/decision?environment=Dev", AdminToken,
            """{"decision":"accept","reason":"Not replayed yet."}""");
        Assert.Equal(HttpStatusCode.Conflict, acceptedEarly.StatusCode);

        using var reviewedExpectations = await server.SendJsonAsync(HttpMethod.Put,
            $"admin/api/reviews/{runId}/groups/{activeGroupId}/candidates/{candidate.CandidateId}/expectations?environment=Dev", AdminToken,
            JsonSerializer.Serialize(new
            {
                reason = "Reviewed the expected route.",
                expectations = new
                {
                    affectedCases = new[]
                    {
                        new { traceRequestId = first.RequestId, turns = new[] { new { question = "Who is Theseus?", expectedScope = "Game", expectedIntent = "MechanicsLore", expectedEntity = "Theseus" } } }
                    },
                    goldenExampleIds = Array.Empty<Guid>()
                }
            }));
        Assert.Equal(HttpStatusCode.OK, reviewedExpectations.StatusCode);
        using (JsonDocument reviewedJson = JsonDocument.Parse(await reviewedExpectations.Content.ReadAsStringAsync(cancellationToken)))
        {
            Assert.True(reviewedJson.RootElement.GetProperty("expectationsReviewed").GetBoolean());
            Assert.Equal("Proposed", reviewedJson.RootElement.GetProperty("status").GetString());
        }

        using var edited = await server.SendJsonAsync(HttpMethod.Put,
            $"admin/api/reviews/{runId}/groups/{activeGroupId}/candidates/{candidate.CandidateId}/patch?environment=Dev", AdminToken,
            """{"reason":"Use the phrase seen in the second trace.","patch":{"type":"route_alias","alias":{"phrase":"robot stat info","intent":"StructuredRobot","priority":5,"languageId":0}}}""");
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using (JsonDocument editedJson = JsonDocument.Parse(await edited.Content.ReadAsStringAsync(cancellationToken)))
        {
            Assert.False(editedJson.RootElement.GetProperty("expectationsReviewed").GetBoolean());
            Assert.Equal("NeedsExpectations", editedJson.RootElement.GetProperty("status").GetString());
        }

        using var rejected = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/groups/{activeGroupId}/candidates/{candidate.CandidateId}/decision?environment=Dev", AdminToken,
            """{"decision":"reject","reason":"Not a useful alias."}""");
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        using var cancelled = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/cancel?environment=Dev", AdminToken, "{}");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var details = await server.ClientWithToken(AdminToken).GetAsync($"admin/api/reviews/{runId}?environment=Dev", cancellationToken);
        using JsonDocument detailsJson = JsonDocument.Parse(await details.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("Cancelled", detailsJson.RootElement.GetProperty("run").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Candidate_replay_checklist_and_apply_create_only_a_new_Dev_draft()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await TestServer.CreateAsync(cancellationToken, new PassingReviewAnswerer());
        Guid traceId = Guid.NewGuid();
        var trace = new SparkyTraceEvent(Guid.NewGuid(), traceId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Nia?", Answer: "Nia served in the 3rd fleet.", EffectiveIntent: "MechanicsLore",
            SelectedSourceIds: ["lore-nia"]);
        await server.TraceStore.AppendAsync(trace, SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        var golden = await server.TraceStore.CreateEvaluationExampleAsync(traceId, SparkyApiProfile.Dev,
            "MechanicsLore", [], cancellationToken,
            [new SparkyEvaluationTurn("Who is Nia?", "Game", "MechanicsLore", "Nia", ["lore-nia"])],
            "Reviewed Nia routing baseline.");
        Assert.NotNull(golden);
        await server.TraceStore.MarkEvaluationGoldenAsync(golden!.ExampleId, SparkyApiProfile.Dev, "Reviewed baseline", cancellationToken: cancellationToken);

        using var started = await server.SendJsonAsync(HttpMethod.Post, "admin/api/reviews", AdminToken,
            $$"""{"filter":{"profile":"Dev","maximumTraceCount":10},"selectedTraceRequestIds":["{{traceId}}"]}""");
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        using JsonDocument startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
        Guid runId = startedJson.RootElement.GetProperty("run").GetProperty("runId").GetGuid();
        Guid groupId = Assert.Single(startedJson.RootElement.GetProperty("groups").EnumerateArray()).GetProperty("groupId").GetGuid();
        string activeRevision = startedJson.RootElement.GetProperty("run").GetProperty("targetDevRevisionId").GetString()!;
        Guid candidateId = Guid.NewGuid();
        string targetBundleVersion = startedJson.RootElement.GetProperty("run").GetProperty("targetDevBundleVersion").GetString()!;
        var candidate = new SparkyReviewCandidate(candidateId, runId, groupId, SparkyApiProfile.Dev,
            SparkyReviewCandidateStatus.NeedsExpectations,
            """{"type":"answer_generation_settings","temperature":0.4,"topP":null}""",
            """{"sourceProfile":"Dev","targetDevRevisionId":"stale-revision","targetDevBundleVersion":"stale-bundle","confidence":"High","evidenceReferences":[],"rationale":"Adjust answer generation temperature."}""",
            null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await server.TraceStore.SaveReviewCandidateAsync(candidate, cancellationToken);

        using var expectations = await server.SendJsonAsync(HttpMethod.Put,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/expectations?environment=Dev", AdminToken,
            JsonSerializer.Serialize(new
            {
                reason = "Reviewed structured route and fact checklist.",
                expectations = new
                {
                    affectedCases = new[]
                    {
                        new
                        {
                            traceRequestId = traceId,
                            turns = new[]
                            {
                                new { question = "Who is Nia?", expectedScope = "Game", expectedIntent = "MechanicsLore", expectedEntity = "Nia", expectedSourceIds = new[] { "lore-nia" }, requiredFacts = new[] { "served in the 3rd fleet" } }
                            }
                        }
                    },
                    goldenExampleIds = new[] { golden.ExampleId }
                }
            }));
        Assert.Equal(HttpStatusCode.OK, expectations.StatusCode);

        using var replayed = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/replay?environment=Dev", AdminToken, "{}");
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        using JsonDocument replayedJson = JsonDocument.Parse(await replayed.Content.ReadAsStringAsync(cancellationToken));
        Guid replayId = replayedJson.RootElement.GetProperty("replayId").GetGuid();
        Assert.Equal("NeedsExpectations", replayedJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, replayedJson.RootElement.GetProperty("pendingChecklistCount").GetInt32());
        Assert.Equal(1, replayedJson.RootElement.GetProperty("goldenCaseCount").GetInt32());

        using var checklist = await server.SendJsonAsync(HttpMethod.Put,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/checklist?environment=Dev", AdminToken,
            $$"""{"caseId":"{{traceId}}","passed":true,"reason":"Verified in the cited local source."}""");
        Assert.Equal(HttpStatusCode.OK, checklist.StatusCode);
        using JsonDocument checklistJson = JsonDocument.Parse(await checklist.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("Validated", checklistJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, checklistJson.RootElement.GetProperty("pendingChecklistCount").GetInt32());

        using var accepted = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/decision?environment=Dev", AdminToken,
            """{"decision":"accept","reason":"Approved after replay."}""");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var applied = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/apply?environment=Dev", AdminToken,
            JsonSerializer.Serialize(new { candidateIds = new[] { candidateId }, reason = "Apply the reviewed answer setting." }));
        Assert.Equal(HttpStatusCode.Conflict, applied.StatusCode);
        using JsonDocument staleApplyJson = JsonDocument.Parse(await applied.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("review_candidate_conflict", staleApplyJson.RootElement.GetProperty("error").GetString());

        SparkyReviewCandidate acceptedCandidate = Assert.Single(await server.TraceStore.GetReviewCandidatesAsync(
            runId, groupId, SparkyApiProfile.Dev, cancellationToken));
        var currentCandidate = acceptedCandidate with
        {
            ProvenanceJson = JsonSerializer.Serialize(new
            {
                sourceProfile = "Dev",
                sourceRevisionId = (string?)null,
                sourceBundleVersion = (string?)null,
                targetDevRevisionId = activeRevision,
                targetDevBundleVersion = targetBundleVersion,
                confidence = "High",
                evidenceReferences = Array.Empty<object>(),
                rationale = "Adjust answer generation temperature."
            })
        };
        await server.TraceStore.SaveReviewCandidateAsync(currentCandidate, cancellationToken);

        using var successfulApply = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/apply?environment=Dev", AdminToken,
            JsonSerializer.Serialize(new { candidateIds = new[] { candidateId }, reason = "Apply the reviewed answer setting." }));
        Assert.Equal(HttpStatusCode.OK, successfulApply.StatusCode);
        using JsonDocument appliedJson = JsonDocument.Parse(await successfulApply.Content.ReadAsStringAsync(cancellationToken));
        string draftRevision = appliedJson.RootElement.GetProperty("draftRevisionId").GetString()!;
        Assert.True(appliedJson.RootElement.GetProperty("applied").GetBoolean());
        Assert.NotEqual(replayId, appliedJson.RootElement.GetProperty("combinedReplayId").GetGuid());

        using var profileResponse = await server.ClientWithToken(AdminToken).GetAsync("admin/api/profiles/Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);
        using JsonDocument profileJson = JsonDocument.Parse(await profileResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(activeRevision, profileJson.RootElement.GetProperty("summary").GetProperty("activeRevisionId").GetString());
        Assert.Equal(draftRevision, profileJson.RootElement.GetProperty("draftRevisionId").GetString());
        Assert.Equal(0.4, profileJson.RootElement.GetProperty("draftConfiguration").GetProperty("answerTemperature").GetDouble());

        using var allCandidates = await server.ClientWithToken(AdminToken).GetAsync(
            $"admin/api/reviews/{runId}/candidates?environment=Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, allCandidates.StatusCode);
        using JsonDocument allCandidatesJson = JsonDocument.Parse(await allCandidates.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("Accepted", Assert.Single(allCandidatesJson.RootElement.EnumerateArray()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Live_trace_candidate_replay_uses_the_Dev_golden_set()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await TestServer.CreateAsync(cancellationToken, new PassingReviewAnswerer());
        Guid liveTraceId = Guid.NewGuid();
        await server.TraceStore.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), liveTraceId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Nia?", Answer: "Nia served in the 3rd fleet.", EffectiveIntent: "MechanicsLore",
            SelectedSourceIds: ["lore-nia"]), SparkyApiProfile.Live, captureContent: true, cancellationToken);
        Guid devTraceId = Guid.NewGuid();
        await server.TraceStore.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), devTraceId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Nia?", Answer: "Nia served in the 3rd fleet.", EffectiveIntent: "MechanicsLore",
            SelectedSourceIds: ["lore-nia"]), SparkyApiProfile.Dev, captureContent: true, cancellationToken);
        SparkyEvaluationExample? devGolden = await server.TraceStore.CreateEvaluationExampleAsync(devTraceId, SparkyApiProfile.Dev,
            "MechanicsLore", [], cancellationToken,
            [new SparkyEvaluationTurn("Who is Nia?", "Game", "MechanicsLore", "Nia", ["lore-nia"])],
            "Protected Dev baseline.");
        Assert.NotNull(devGolden);
        await server.TraceStore.MarkEvaluationGoldenAsync(devGolden!.ExampleId, SparkyApiProfile.Dev,
            "Protected Dev baseline", cancellationToken: cancellationToken);

        using var started = await server.SendJsonAsync(HttpMethod.Post, "admin/api/reviews", AdminToken,
            $$"""{"filter":{"profile":"Live","maximumTraceCount":10},"selectedTraceRequestIds":["{{liveTraceId}}"]}""");
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        using JsonDocument startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
        Guid runId = startedJson.RootElement.GetProperty("run").GetProperty("runId").GetGuid();
        Guid groupId = Assert.Single(startedJson.RootElement.GetProperty("groups").EnumerateArray()).GetProperty("groupId").GetGuid();
        string targetRevision = startedJson.RootElement.GetProperty("run").GetProperty("targetDevRevisionId").GetString()!;
        string targetBundle = startedJson.RootElement.GetProperty("run").GetProperty("targetDevBundleVersion").GetString()!;
        Guid candidateId = Guid.NewGuid();
        await server.TraceStore.SaveReviewCandidateAsync(new SparkyReviewCandidate(candidateId, runId, groupId,
            SparkyApiProfile.Live, SparkyReviewCandidateStatus.NeedsExpectations,
            """{"type":"answer_generation_settings","temperature":0.4,"topP":null}""",
            JsonSerializer.Serialize(new
            {
                sourceProfile = "Live", sourceRevisionId = (string?)null, sourceBundleVersion = (string?)null,
                targetDevRevisionId = targetRevision, targetDevBundleVersion = targetBundle,
                confidence = "High", evidenceReferences = Array.Empty<object>(), rationale = "Test candidate."
            }), null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), cancellationToken);

        using var expectations = await server.SendJsonAsync(HttpMethod.Put,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/expectations?environment=Live", AdminToken,
            JsonSerializer.Serialize(new
            {
                reason = "Review affected trace and Dev regression case.",
                expectations = new
                {
                    affectedCases = new[]
                    {
                        new { traceRequestId = liveTraceId, turns = new[] { new { question = "Who is Nia?", expectedScope = "Game", expectedIntent = "MechanicsLore", expectedEntity = "Nia", expectedSourceIds = new[] { "lore-nia" } } } }
                    },
                    goldenExampleIds = new[] { devGolden.ExampleId }
                }
            }));
        Assert.Equal(HttpStatusCode.OK, expectations.StatusCode);

        using var replay = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/replay?environment=Live", AdminToken, "{}");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using JsonDocument replayJson = JsonDocument.Parse(await replay.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(1, replayJson.RootElement.GetProperty("goldenCaseCount").GetInt32());
        Assert.Equal("Validated", replayJson.RootElement.GetProperty("status").GetString());

        using var accepted = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateId}/decision?environment=Live", AdminToken,
            """{"decision":"accept","reason":"Live trace correction passed Dev regression replay."}""");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var applied = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/apply?environment=Live", AdminToken,
            JsonSerializer.Serialize(new { candidateIds = new[] { candidateId }, reason = "Apply reviewed correction as a Dev draft." }));
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        using JsonDocument appliedJson = JsonDocument.Parse(await applied.Content.ReadAsStringAsync(cancellationToken));
        Assert.True(appliedJson.RootElement.GetProperty("applied").GetBoolean());
        Guid combinedReplayId = appliedJson.RootElement.GetProperty("combinedReplayId").GetGuid();
        using var combined = await server.ClientWithToken(AdminToken).GetAsync($"admin/api/replays/{combinedReplayId}?environment=Dev", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, combined.StatusCode);
        using JsonDocument combinedJson = JsonDocument.Parse(await combined.Content.ReadAsStringAsync(cancellationToken));
        Assert.Contains(combinedJson.RootElement.GetProperty("results").EnumerateArray(),
            result => result.GetProperty("isGolden").GetBoolean());
    }

    [Fact]
    public async Task Combined_replay_regression_blocks_saving_the_Dev_draft()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await TestServer.CreateAsync(cancellationToken, new PassingReviewAnswerer(failCombinedReplay: true));
        Guid traceId = Guid.NewGuid();
        await server.TraceStore.AppendAsync(new SparkyTraceEvent(Guid.NewGuid(), traceId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
            Question: "Who is Nia?", Answer: "Nia served in the 3rd fleet.", EffectiveIntent: "MechanicsLore",
            SelectedSourceIds: ["lore-nia"]), SparkyApiProfile.Dev, true, cancellationToken);
        using var started = await server.SendJsonAsync(HttpMethod.Post, "admin/api/reviews", AdminToken,
            $$"""{"filter":{"profile":"Dev","maximumTraceCount":10},"selectedTraceRequestIds":["{{traceId}}"]}""");
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        using JsonDocument startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
        Guid runId = startedJson.RootElement.GetProperty("run").GetProperty("runId").GetGuid();
        Guid groupId = Assert.Single(startedJson.RootElement.GetProperty("groups").EnumerateArray()).GetProperty("groupId").GetGuid();
        string activeRevision = startedJson.RootElement.GetProperty("run").GetProperty("targetDevRevisionId").GetString()!;
        string targetBundleVersion = startedJson.RootElement.GetProperty("run").GetProperty("targetDevBundleVersion").GetString()!;
        Guid[] candidateIds = [Guid.NewGuid(), Guid.NewGuid()];
        string[] patches =
        [
            """{"type":"answer_generation_settings","temperature":0.4,"topP":null}""",
            """{"type":"answer_generation_settings","temperature":null,"topP":0.8}"""
        ];

        for (int index = 0; index < candidateIds.Length; index++)
        {
            var candidate = new SparkyReviewCandidate(candidateIds[index], runId, groupId, SparkyApiProfile.Dev,
                SparkyReviewCandidateStatus.NeedsExpectations, patches[index],
                JsonSerializer.Serialize(new { sourceProfile = "Dev", targetDevRevisionId = activeRevision, targetDevBundleVersion = targetBundleVersion, confidence = "High", evidenceReferences = Array.Empty<object>(), rationale = "Reviewed setting." }),
                null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            await server.TraceStore.SaveReviewCandidateAsync(candidate, cancellationToken);
            using var expectations = await server.SendJsonAsync(HttpMethod.Put,
                $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateIds[index]}/expectations?environment=Dev", AdminToken,
                JsonSerializer.Serialize(new
                {
                    reason = "Reviewed expected routing.",
                    expectations = new
                    {
                        affectedCases = new[]
                        {
                            new { traceRequestId = traceId, turns = new[] { new { question = "Who is Nia?", expectedScope = "Game", expectedIntent = "MechanicsLore", expectedEntity = "Nia", expectedSourceIds = new[] { "lore-nia" } } } }
                        },
                        goldenExampleIds = Array.Empty<Guid>()
                    }
                }));
            Assert.Equal(HttpStatusCode.OK, expectations.StatusCode);
            using var replay = await server.SendJsonAsync(HttpMethod.Post,
                $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateIds[index]}/replay?environment=Dev", AdminToken, "{}");
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var accept = await server.SendJsonAsync(HttpMethod.Post,
                $"admin/api/reviews/{runId}/groups/{groupId}/candidates/{candidateIds[index]}/decision?environment=Dev", AdminToken,
                """{"decision":"accept","reason":"Individual replay passed."}""");
            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        }

        using var applied = await server.SendJsonAsync(HttpMethod.Post,
            $"admin/api/reviews/{runId}/apply?environment=Dev", AdminToken,
            JsonSerializer.Serialize(new { candidateIds, reason = "Check combined settings." }));
        Assert.Equal(HttpStatusCode.Conflict, applied.StatusCode);
        using JsonDocument applyJson = JsonDocument.Parse(await applied.Content.ReadAsStringAsync(cancellationToken));
        Assert.False(applyJson.RootElement.GetProperty("applied").GetBoolean());
        Assert.Equal("Regression", applyJson.RootElement.GetProperty("status").GetString());
        Assert.True(applyJson.RootElement.GetProperty("failedAssertionCount").GetInt32() > 0);

        using var profileResponse = await server.ClientWithToken(AdminToken).GetAsync("admin/api/profiles/Dev", cancellationToken);
        using JsonDocument profileJson = JsonDocument.Parse(await profileResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(activeRevision, profileJson.RootElement.GetProperty("summary").GetProperty("activeRevisionId").GetString());
        Assert.Equal(JsonValueKind.Null, profileJson.RootElement.GetProperty("draftRevisionId").ValueKind);
    }

    private sealed class TestServer : IAsyncDisposable
    {
        private const string AdminToken = SparkyTraceReviewEndpointTests.AdminToken;
        private readonly WebApplication _app;
        private readonly string _directory;

        private TestServer(WebApplication app, string directory, SparkyTraceStore traceStore, int port)
        {
            _app = app;
            _directory = directory;
            TraceStore = traceStore;
            Client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/")
            };
        }

        public HttpClient Client { get; }
        public SparkyTraceStore TraceStore { get; }
        public Uri BaseAddress => Client.BaseAddress!;

        public static async Task<TestServer> CreateAsync(CancellationToken cancellationToken, ISparkyReplayAnswerer? answerer = null)
        {
            int port;
            using (var listener = new TcpListener(IPAddress.Loopback, 0))
            {
                listener.Start();
                port = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            string directory = Path.Combine(Path.GetTempPath(), $"sparky-review-api-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            var options = new SparkyServiceOptions(
                "unused.json", new Uri("https://127.0.0.1:5080/"), null!, DevToken, "http://localhost:1234/v1",
                "test-model", null, 8192, 2000, 2000, 700, TimeSpan.FromSeconds(10), 1, null, LiveToken,
                Path.Combine(directory, "traces.db"), AdminServiceUri: new Uri("https://127.0.0.1:5081/"), AdminApiToken: AdminToken);
            SparkyKnowledgeBundle bundle = CreateBundle();
            var traceStore = new SparkyTraceStore(options.TraceDatabasePath!);
            var profileManager = new SparkyProfileManager(traceStore, new FakeBundleCatalog(bundle), options, bundle);
            await profileManager.InitializeAsync(cancellationToken);
            var replayService = new SparkyReplayService(traceStore, profileManager, new SparkyConcurrencyLimiter(), options, answerer);
            var traceReviewService = new SparkyTraceReviewService(traceStore,
                profile => profileManager.TryGetSnapshot(profile, out var snapshot) ? snapshot : null,
                replayService,
                () => profileManager.TryGetTargetSnapshot(SparkyApiProfile.Dev, out var target) ? target : null,
                profileManager);
            var builder = WebApplication.CreateSlimBuilder();
            builder.Services.ConfigureHttpJsonOptions(jsonOptions =>
                jsonOptions.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, port));
            var app = builder.Build();
            SparkyAdminEndpoints.Map(app, new SparkyAdminAuthentication(AdminToken, DevToken, LiveToken), traceStore,
                options, bundle, new SparkyTunnelStatusRegistry(), profileManager,
                replayService,
                traceReviewService: traceReviewService);
            await app.StartAsync(cancellationToken);
            return new TestServer(app, directory, traceStore, port);
        }

        public HttpClient ClientWithToken(string token)
        {
            var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = Client.BaseAddress };
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public async Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string path, string token, string json)
        {
            using var request = new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return await Client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync(TestContext.Current.CancellationToken);
            await _app.DisposeAsync();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }

        private static SparkyKnowledgeBundle CreateBundle() => new(
            SparkyKnowledgeBundle.CurrentSchemaVersion,
            new SparkyBundleManifest("review-test-bundle", "review-test", DateTimeOffset.UtcNow,
                new Dictionary<int, string>(), new Dictionary<string, string> { ["test"] = "test" }),
            [new SparkySupportedLanguage(0, "English", "test-language", new Dictionary<string, string>())],
            [new WeaponItem { DefinitionName = "def_test_item", DisplayName = "Test item" }], [], [],
            new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));

        private sealed class FakeBundleCatalog(SparkyKnowledgeBundle bundle) : ISparkyBundleCatalog
        {
            public void RegisterExisting(string version, string path, SparkyKnowledgeBundle existing) { }
            public IReadOnlyList<SparkyBundleInfo> List() => [];
            public SparkyKnowledgeBundle GetRequired(string version) => bundle;
            public Task<SparkyBundleInfo> StageAsync(Stream input, CancellationToken cancellationToken) => throw new NotSupportedException();
        }
    }

    private sealed class PassingReviewAnswerer(bool failCombinedReplay = false) : ISparkyReplayAnswerer
    {
        public Task<SparkyReplayStep> AnswerAsync(
            string question,
            SparkyProfileSnapshot snapshot,
            IReadOnlyList<SparkyConversationTurn> contextTurns,
            string? contextSummary,
            SparkyPendingClarification? pendingClarification,
            CancellationToken cancellationToken,
            SparkyLiveKnowledgeReadView? liveKnowledge)
        {
            bool combinedCandidate = failCombinedReplay && snapshot.RevisionId.StartsWith("review-merge-", StringComparison.Ordinal);
            var output = new SparkyReplayOutput(
                "answered", "MechanicsLore", ["Nia"], [combinedCandidate ? "wrong-source" : "lore-nia"], "Nia served in the 3rd fleet.", "Game",
                Metadata: new SparkyReplayProfileMetadata(snapshot.Configuration.ModelId, snapshot.RevisionId,
                    snapshot.Bundle.Manifest.BundleVersion, snapshot.Configuration.AnswerTemperature,
                    snapshot.Configuration.AnswerTopP, snapshot.Configuration.ConversationHistoryTurns,
                    snapshot.Configuration.ConversationHistoryCharacters),
                EffectiveIntent: "MechanicsLore", ResolverOutcome: "resolved");
            return Task.FromResult(new SparkyReplayStep(output, new SparkyConversationUpdate(null, null, null)));
        }
    }
}
