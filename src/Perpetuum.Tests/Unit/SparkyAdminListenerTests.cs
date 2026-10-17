using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyAdminListenerTests
{
    private const string AdminToken = "sparky-admin-token-that-is-at-least-32-characters";
    private const string DevToken = "sparky-dev-token-that-is-at-least-32-characters-long";
    private const string LiveToken = "sparky-live-token-that-is-at-least-32-characters-long";

    [Fact]
    public void Glossary_explains_each_decision_path_code()
    {
        string[] codes =
        [
            "request_received", "request_queued", "request_rejected", "request_dropped", "request_status_unknown",
            "ingress_not_observed", "interpretation_not_observed", "retrieval_not_observed",
            "route_selected_by_model", "route_selected_by_fallback", "route_selected_by_alias", "route_selected_by_context",
            "route_changed_by_scope_policy", "route_alias_excluded", "route_decision_unavailable",
            "resolver_resolved", "resolver_not_found", "resolver_ambiguous", "resolver_unsupported",
            "resolver_missing_evidence", "resolver_unavailable", "resolver_not_run", "retrieval_result_unavailable",
            "answer_not_reached", "answer_generated", "answer_generation_failed", "delivery_not_observed",
            "delivery_succeeded", "delivery_failed"
        ];

        var entries = SparkyAdminGlossary.GetEntries();

        foreach (string code in codes)
        {
            Assert.Contains(entries, entry => entry.Category == "Decision path code" && entry.Term == code &&
                !string.IsNullOrWhiteSpace(entry.Meaning) && !string.IsNullOrWhiteSpace(entry.WhenToUse));
        }
    }

    [Fact]
    public async Task AdminApiRequiresItsOwnTokenAndDoesNotExposeGameApiRoutes()
    {
        int port = GetAvailablePort();
        string traceDirectory = Path.Combine(Path.GetTempPath(), $"sparky-admin-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(traceDirectory);
        var options = new SparkyServiceOptions(
            "unused.json",
            new Uri("https://127.0.0.1:5080/"),
            null!,
            DevToken,
            "http://localhost:1234/v1",
            "test-model",
            null,
            8192,
            2000,
            2000,
            700,
            TimeSpan.FromSeconds(10),
            1,
            null,
            LiveToken,
            Path.Combine(traceDirectory, "traces.db"),
            AdminServiceUri: new Uri("https://127.0.0.1:5081/"),
            AdminApiToken: AdminToken);
        var bundle = CreateEmptyBundle();
        var traceStore = new SparkyTraceStore(options.TraceDatabasePath!);
        var traceRequestId = Guid.NewGuid();
        await traceStore.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), traceRequestId, "AI", "answer", "answered", DateTimeOffset.UtcNow,
            Intent: "MechanicsLore", Question: "Who is Theseus?", Answer: "A local record identifies Theseus.",
            EffectiveIntent: "StructuredRobot", EffectiveFocus: "CompareStats", ResolverCategory: "comparison_facts",
            ResolverOutcome: "resolved", ContextMessageCount: 2, ContextCharacterCount: 80,
            ConversationHistoryTurns: 8, ConversationHistoryCharacters: 4000,
            ContextTurns: [new("user", "Kain top speed"), new("assistant", "Verified local data.")],
            ComparisonSubjectCount: 2, ComparisonAttributeCategory: "MaximumSpeed", ComparisonResultCategory: "resolved",
            ComparisonDiagnostics: new("Robot", [new("Kain", "conversation_context"), new("Tyrannos", "current_question")],
                "maximum speed", "resolved", [new("Maximum speed", ["103.32", "93.6"], "kph", "9.72", "Kain")])),
            SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        await traceStore.AppendBatchAsync(
        [
            new SparkyTraceEvent(Guid.NewGuid(), traceRequestId, "AI", "interpretation", "completed", DateTimeOffset.UtcNow,
                RouteDecision: new SparkyRouteDecisionDiagnostics("route_alias", "literal_alias_match", "robot stats")),
            new SparkyTraceEvent(Guid.NewGuid(), traceRequestId, "AI", "retrieval", "completed", DateTimeOffset.UtcNow,
                SelectedSourceIds: ["robot:kain"],
                ResolverDiagnostics: new SparkyResolverDiagnostics("robot_stats", "robot", "resolved",
                    References: [new("def_kain", "Kain")]))
        ], SparkyApiProfile.Dev, captureContent: true, TestContext.Current.CancellationToken);
        Guid uncapturedTraceId = Guid.NewGuid();
        await traceStore.AppendAsync(new SparkyTraceEvent(
            Guid.NewGuid(), uncapturedTraceId, "AI", "retrieval", "completed", DateTimeOffset.UtcNow,
            ResolverDiagnostics: new SparkyResolverDiagnostics("item_stats", "item", "not_found",
                References: [new("private_definition", "Private display")]),
            RouteDecision: new SparkyRouteDecisionDiagnostics("route_alias", "literal_alias_match", "private phrase")),
            SparkyApiProfile.Dev, captureContent: false, TestContext.Current.CancellationToken);
        var profileManager = new SparkyProfileManager(traceStore, new FakeBundleCatalog(bundle), options, bundle);
        await profileManager.InitializeAsync(TestContext.Current.CancellationToken);
        var tunnelStatuses = new SparkyTunnelStatusRegistry();
        tunnelStatuses.Register("game-api", enabled: false);
        tunnelStatuses.Register("admin-panel", enabled: false);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();
        using var authentication = new SparkyAdminAuthentication(AdminToken, DevToken, LiveToken);
        SparkyAdminEndpoints.Map(
            app, authentication, traceStore, options, bundle, tunnelStatuses, profileManager,
            new SparkyReplayService(traceStore, profileManager, new SparkyConcurrencyLimiter(), options));
        await app.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };

            using var noToken = await client.GetAsync("admin/api/health", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);

            using var gameToken = await GetWithBearerAsync(client, "admin/api/health", DevToken);
            Assert.Equal(HttpStatusCode.Unauthorized, gameToken.StatusCode);

            using var liveToken = await GetWithBearerAsync(client, "admin/api/health", LiveToken);
            Assert.Equal(HttpStatusCode.Unauthorized, liveToken.StatusCode);

            using var adminToken = await GetWithBearerAsync(client, "admin/api/health", AdminToken);
            Assert.Equal(HttpStatusCode.OK, adminToken.StatusCode);
            string health = await adminToken.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("test-model", health, StringComparison.Ordinal);
            Assert.DoesNotContain(AdminToken, health, StringComparison.Ordinal);

            using var noTokenKnowledge = await client.GetAsync("admin/api/knowledge?environment=Dev", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, noTokenKnowledge.StatusCode);
            using var knowledge = await GetWithBearerAsync(client, "admin/api/knowledge?environment=Dev&kind=item&limit=1", AdminToken);
            Assert.Equal(HttpStatusCode.OK, knowledge.StatusCode);
            using var knowledgeJson = JsonDocument.Parse(await knowledge.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("Dev", knowledgeJson.RootElement.GetProperty("profile").GetString());
            Assert.Equal("test-bundle-version", knowledgeJson.RootElement.GetProperty("bundleVersion").GetString());
            Assert.Empty(knowledgeJson.RootElement.GetProperty("knowledgeOverlays").EnumerateArray());
            Assert.Equal("English", knowledgeJson.RootElement.GetProperty("supportedLanguages")[0].GetProperty("name").GetString());
            string knowledgeRevisionId = knowledgeJson.RootElement.GetProperty("revisionId").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(knowledgeRevisionId));
            using var knowledgeRecord = await GetWithBearerAsync(client,
                $"admin/api/knowledge/item/def_test_item?environment=Dev&revisionId={Uri.EscapeDataString(knowledgeRevisionId)}&languageId=0", AdminToken);
            Assert.Equal(HttpStatusCode.OK, knowledgeRecord.StatusCode);
            string knowledgeRecordBody = await knowledgeRecord.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("def_test_item", knowledgeRecordBody, StringComparison.Ordinal);
            Assert.Contains("generated item catalog", knowledgeRecordBody, StringComparison.Ordinal);
            using var invalidKnowledgeLanguage = await GetWithBearerAsync(client,
                $"admin/api/knowledge/item/def_test_item?environment=Dev&revisionId={Uri.EscapeDataString(knowledgeRevisionId)}&languageId=99", AdminToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalidKnowledgeLanguage.StatusCode);
            using var historicalKnowledge = await GetWithBearerAsync(client,
                $"admin/api/knowledge?environment=Dev&revisionId={Uri.EscapeDataString(knowledgeRevisionId)}", AdminToken);
            Assert.Equal(HttpStatusCode.OK, historicalKnowledge.StatusCode);
            Assert.Contains(knowledgeRevisionId,
                await historicalKnowledge.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            using var crossProfileRevision = await GetWithBearerAsync(client,
                $"admin/api/knowledge?environment=Live&revisionId={Uri.EscapeDataString(knowledgeRevisionId)}", AdminToken);
            Assert.Equal(HttpStatusCode.NotFound, crossProfileRevision.StatusCode);
            using var invalidKnowledgeBounds = await GetWithBearerAsync(client,
                "admin/api/knowledge?environment=Dev&limit=51", AdminToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalidKnowledgeBounds.StatusCode);

            using var panel = await client.GetAsync("sparky-admin/", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
            string panelHtml = await panel.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Sparky Admin", panelHtml, StringComparison.Ordinal);
            Assert.Contains("Knowledge explorer", panelHtml, StringComparison.Ordinal);
            Assert.Contains("knowledge-record-list", panelHtml, StringComparison.Ordinal);
            Assert.Contains("knowledge-overlay-list", panelHtml, StringComparison.Ordinal);
            Assert.Contains("Decision path", panelHtml, StringComparison.Ordinal);
            Assert.Contains("decision-path-list", panelHtml, StringComparison.Ordinal);
            Assert.Contains("decision-path-glossary", panelHtml, StringComparison.Ordinal);

            using var gameHealth = await GetWithBearerAsync(client, "health", AdminToken);
            Assert.Equal(HttpStatusCode.NotFound, gameHealth.StatusCode);

            using var gameAnswer = await GetWithBearerAsync(client, "v1/answer", AdminToken);
            Assert.Equal(HttpStatusCode.NotFound, gameAnswer.StatusCode);

            using var invalidFilter = await GetWithBearerAsync(client, "admin/api/traces?limit=1000", AdminToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalidFilter.StatusCode);

            using var noTokenTrace = await client.GetAsync($"admin/api/traces/{traceRequestId}?environment=Dev", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, noTokenTrace.StatusCode);
            using var gameTokenTrace = await GetWithBearerAsync(client, $"admin/api/traces/{traceRequestId}?environment=Dev", DevToken);
            Assert.Equal(HttpStatusCode.Unauthorized, gameTokenTrace.StatusCode);
            using var traceDetail = await GetWithBearerAsync(client, $"admin/api/traces/{traceRequestId}?environment=Dev", AdminToken);
            Assert.Equal(HttpStatusCode.OK, traceDetail.StatusCode);
            using var traceDetailJson = JsonDocument.Parse(await traceDetail.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.True(traceDetailJson.RootElement.TryGetProperty("trace", out _));
            Assert.True(traceDetailJson.RootElement.TryGetProperty("labels", out _));
            Assert.Contains("decisionPath", traceDetailJson.RootElement.GetRawText(), StringComparison.Ordinal);
            JsonElement evaluationSourceEvent = traceDetailJson.RootElement.GetProperty("trace").GetProperty("events")
                .EnumerateArray().First(traceEvent => traceEvent.TryGetProperty("contextTurns", out _));
            JsonElement capturedTurns = evaluationSourceEvent.GetProperty("contextTurns");
            Assert.Equal("user", capturedTurns[0].GetProperty("role").GetString());
            Assert.Equal("Kain top speed", capturedTurns[0].GetProperty("content").GetString());
            Assert.Equal("assistant", capturedTurns[1].GetProperty("role").GetString());
            Assert.Equal("Who is Theseus?", evaluationSourceEvent.GetProperty("question").GetString());

            using var panelScript = await client.GetAsync("sparky-admin/app.js", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, panelScript.StatusCode);
            string panelScriptContent = await panelScript.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("function capturedEvaluationQuestions(events)", panelScriptContent, StringComparison.Ordinal);
            Assert.Contains("historyQuestions.slice(-11)", panelScriptContent, StringComparison.Ordinal);
            Assert.Contains("evaluation-context-status", panelScriptContent, StringComparison.Ordinal);
            Assert.Contains("function knowledgeOverlayDraftConfiguration(details, revisionId, overlays)", panelScriptContent, StringComparison.Ordinal);
            Assert.Contains("function profileConfigurationOverlays(details)", panelScriptContent, StringComparison.Ordinal);
            Assert.Contains("output.effectiveIntent", panelScriptContent, StringComparison.Ordinal);
            Assert.Contains("output.resolverReferences", panelScriptContent, StringComparison.Ordinal);
            using var uncapturedTrace = await GetWithBearerAsync(client, $"admin/api/traces/{uncapturedTraceId}?environment=Dev", AdminToken);
            string uncapturedBody = await uncapturedTrace.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, uncapturedTrace.StatusCode);
            Assert.DoesNotContain("Private display", uncapturedBody, StringComparison.Ordinal);
            Assert.DoesNotContain("private phrase", uncapturedBody, StringComparison.Ordinal);

            var activeConfiguration = (await profileManager.GetDetailsAsync(SparkyApiProfile.Dev, TestContext.Current.CancellationToken)).ActiveConfiguration!;
            using var directLiveDraft = await SendJsonWithBearerAsync(client, HttpMethod.Put, "admin/api/profiles/Live/draft", AdminToken,
                JsonSerializer.Serialize(new { configuration = activeConfiguration, reason = "bypass promotion" }));
            Assert.Equal(HttpStatusCode.Conflict, directLiveDraft.StatusCode);
            Assert.Contains("live_requires_promotion", await directLiveDraft.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            using var directLiveActivation = await PostWithBearerAsync(client, "admin/api/profiles/Live/activate", AdminToken,
                JsonSerializer.Serialize(new { revisionId = Guid.NewGuid().ToString("N"), reason = "bypass promotion" }));
            Assert.Equal(HttpStatusCode.Conflict, directLiveActivation.StatusCode);

            var draftConfiguration = activeConfiguration with
            {
                PersonaStyle = "A concise, practical technician.",
                ModelId = "test-model-v2"
            };
            using var savedDraft = await SendJsonWithBearerAsync(client, HttpMethod.Put, "admin/api/profiles/Dev/draft", AdminToken,
                JsonSerializer.Serialize(new { configuration = draftConfiguration, reason = "panel test" }));
            Assert.Equal(HttpStatusCode.OK, savedDraft.StatusCode);
            using var savedDraftJson = JsonDocument.Parse(await savedDraft.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            string revisionId = savedDraftJson.RootElement.GetProperty("revisionId").GetString()!;

            using var validatedDraft = await PostWithBearerAsync(client, "admin/api/profiles/Dev/validate", AdminToken,
                JsonSerializer.Serialize(draftConfiguration));
            Assert.Equal(HttpStatusCode.OK, validatedDraft.StatusCode);
            using var validationJson = JsonDocument.Parse(await validatedDraft.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.True(validationJson.RootElement.GetProperty("valid").GetBoolean());

            using var activatedDraft = await PostWithBearerAsync(client, "admin/api/profiles/Dev/activate", AdminToken,
                JsonSerializer.Serialize(new { revisionId, reason = "panel test" }));
            Assert.Equal(HttpStatusCode.OK, activatedDraft.StatusCode);
            using var profileSummaries = await GetWithBearerAsync(client, "admin/api/profiles", AdminToken);
            Assert.Contains(revisionId, await profileSummaries.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            using var updatedHealth = await GetWithBearerAsync(client, "admin/api/health", AdminToken);
            Assert.Contains("test-model-v2", await updatedHealth.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

            using var feedback = await PostWithBearerAsync(client,
                $"admin/api/traces/{traceRequestId}/feedback?environment=Dev", AdminToken,
                "{\"label\":\"wrong_route\",\"note\":\"Review the selected route\"}");
            Assert.Equal(HttpStatusCode.OK, feedback.StatusCode);

            using var evaluation = await PostWithBearerAsync(client,
                "admin/api/evaluations?environment=Dev", AdminToken,
                "{\"requestId\":\"" + traceRequestId + "\",\"expectedIntent\":\"MechanicsLore\",\"expectedProperties\":[\"entity:Theseus\"]}");
            Assert.Equal(HttpStatusCode.Created, evaluation.StatusCode);

            using var evaluations = await GetWithBearerAsync(client, "admin/api/evaluations?environment=Dev", AdminToken);
            Assert.Equal(HttpStatusCode.OK, evaluations.StatusCode);
            Assert.Contains("Who is Theseus?", await evaluations.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

            using var redactedExport = await GetWithBearerAsync(client,
                $"admin/api/traces/{traceRequestId}/export?environment=Dev", AdminToken);
            string redactedJson = await redactedExport.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, redactedExport.StatusCode);
            Assert.DoesNotContain("Who is Theseus?", redactedJson, StringComparison.Ordinal);
            Assert.DoesNotContain("maximum speed", redactedJson, StringComparison.Ordinal);
            Assert.Contains("contextMessageCount", redactedJson, StringComparison.Ordinal);
            Assert.Contains("effectiveIntent", redactedJson, StringComparison.Ordinal);
            Assert.Contains("\"contextMessageCount\":2", redactedJson, StringComparison.Ordinal);
            Assert.Contains("\"conversationHistoryTurns\":8", redactedJson, StringComparison.Ordinal);
            Assert.Contains("schemaVersion", redactedJson, StringComparison.Ordinal);
            using var contentExport = await GetWithBearerAsync(client,
                $"admin/api/traces/{traceRequestId}/export?environment=Dev&includeContent=true", AdminToken);
            string contentJson = await contentExport.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Who is Theseus?", contentJson, StringComparison.Ordinal);
            Assert.Contains("maximum speed", contentJson, StringComparison.Ordinal);
            Assert.Contains("103.32", contentJson, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
            if (Directory.Exists(traceDirectory)) Directory.Delete(traceDirectory, recursive: true);
        }
    }

    private static async Task<HttpResponseMessage> GetWithBearerAsync(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<HttpResponseMessage> PostWithBearerAsync(HttpClient client, string path, string token, string json)
        => await SendJsonWithBearerAsync(client, HttpMethod.Post, path, token, json);

    private static async Task<HttpResponseMessage> SendJsonWithBearerAsync(HttpClient client, HttpMethod method, string path, string token, string json)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static SparkyKnowledgeBundle CreateEmptyBundle() => new(
        SparkyKnowledgeBundle.CurrentSchemaVersion,
        new SparkyBundleManifest(
            "test-bundle-version",
            "test-revision",
            DateTimeOffset.UtcNow,
            new Dictionary<int, string>(),
            new Dictionary<string, string> { ["test"] = "test" }),
        [new SparkySupportedLanguage(0, "English", "test-language", new Dictionary<string, string>())],
        [new WeaponItem { DefinitionName = "def_test_item", DisplayName = "Test item" }],
        [],
        [],
        new SparkySearchIndex(new Dictionary<string, IReadOnlyList<int>>(), []));

    private sealed class FakeBundleCatalog(SparkyKnowledgeBundle bundle) : ISparkyBundleCatalog
    {
        public void RegisterExisting(string version, string path, SparkyKnowledgeBundle existing) { }
        public IReadOnlyList<SparkyBundleInfo> List() => [];
        public SparkyKnowledgeBundle GetRequired(string version) => bundle;
        public Task<SparkyBundleInfo> StageAsync(Stream input, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
