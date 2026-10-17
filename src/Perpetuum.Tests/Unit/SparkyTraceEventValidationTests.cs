using System.Text;
using Perpetuum.ItemStatsExporter;
using Xunit;

namespace Perpetuum.Tests.Unit;

public sealed class SparkyTraceEventValidationTests
{
    [Fact]
    public void Valid_bounded_game_and_discord_events_are_accepted()
    {
        var events = new[]
        {
            Event("10000000-0000-0000-0000-000000000001", "Game", "queue", "queued"),
            Event("10000000-0000-0000-0000-000000000002", "Discord", "delivery", "sent")
        };

        Assert.True(SparkyTraceEventValidator.TryValidateBatch(events, out _));
    }

    [Theory]
    [InlineData("Webhook", "queue", "queued")]
    [InlineData("Game", "execute_sql", "queued")]
    [InlineData("Game", "queue", "arbitrary user text")]
    public void Unknown_source_stage_or_outcome_is_rejected(string source, string stage, string outcome)
    {
        var traceEvent = Event("10000000-0000-0000-0000-000000000003", source, stage, outcome);

        Assert.False(SparkyTraceEventValidator.TryValidateBatch([traceEvent], out _));
    }

    [Fact]
    public void Oversized_batches_and_detail_fields_are_rejected()
    {
        var repeated = Enumerable.Range(0, 101)
            .Select(index => Event($"10000000-0000-0000-0000-{index + 1:000000000000}", "Game", "queue", "queued"))
            .ToArray();
        var oversizedDetail = Event("10000000-0000-0000-0000-000000000004", "Game", "queue", "queued") with
        {
            DetailCode = new string('a', SparkyTraceEventValidator.MaxDetailCodeCharacters + 1)
        };

        Assert.False(SparkyTraceEventValidator.TryValidateBatch(repeated, out _));
        Assert.False(SparkyTraceEventValidator.TryValidateBatch([oversizedDetail], out _));
    }

    [Fact]
    public void Empty_ids_negative_durations_and_caller_identity_fields_are_rejected()
    {
        var emptyId = Event("10000000-0000-0000-0000-000000000005", "Game", "queue", "queued") with { EventId = Guid.Empty };
        var negativeElapsed = Event("10000000-0000-0000-0000-000000000006", "Game", "queue", "queued") with { ElapsedMilliseconds = -1 };

        Assert.False(SparkyTraceEventValidator.TryValidateBatch([emptyId], out _));
        Assert.False(SparkyTraceEventValidator.TryValidateBatch([negativeElapsed], out _));
        Assert.False(SparkyTraceEventValidator.TryDeserializeBatch(
            Encoding.UTF8.GetBytes("[{\"eventId\":\"10000000-0000-0000-0000-000000000007\",\"requestId\":\"20000000-0000-0000-0000-000000000001\",\"source\":\"Game\",\"stage\":\"queue\",\"outcome\":\"queued\",\"recordedAtUtc\":\"2026-10-14T12:00:00Z\",\"playerId\":\"not-allowed\"}]"), out _));
    }

    [Fact]
    public void Unknown_json_fields_and_oversized_json_are_rejected()
    {
        var unknownField = Encoding.UTF8.GetBytes("[{\"eventId\":\"10000000-0000-0000-0000-000000000008\",\"requestId\":\"20000000-0000-0000-0000-000000000001\",\"source\":\"Game\",\"stage\":\"queue\",\"outcome\":\"queued\",\"recordedAtUtc\":\"2026-10-14T12:00:00Z\",\"environment\":\"Live\"}]");
        var oversized = new byte[SparkyTraceEventValidator.MaxBodyBytes + 1];

        Assert.False(SparkyTraceEventValidator.TryDeserializeBatch(unknownField, out _));
        Assert.False(SparkyTraceEventValidator.TryDeserializeBatch(oversized, out _));
    }

    [Fact]
    public void Live_knowledge_trace_diagnostics_are_bounded_and_hash_validated()
    {
        var valid = new SparkyTraceEvent(
            Guid.Parse("10000000-0000-0000-0000-000000000009"),
            Guid.Parse("20000000-0000-0000-0000-000000000001"),
            "AI", "answer", "answered", new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero),
            LiveKnowledgeProvider: "seasons",
            LiveKnowledgeSchemaVersion: 1,
            LiveKnowledgeHash: new string('a', 64),
            LiveKnowledgeCaptureAgeMinutes: 8.5,
            LiveKnowledgeFreshness: "stale");
        var invalidHash = valid with { LiveKnowledgeHash = "not-a-hash" };
        var invalidFreshness = valid with { LiveKnowledgeFreshness = "unknown" };

        Assert.True(SparkyTraceEventValidator.IsValidStoreEvent(valid));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidHash));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidFreshness));
    }

    [Fact]
    public void Selected_knowledge_evidence_is_bounded_and_uses_supported_metadata()
    {
        var valid = new SparkyTraceEvent(
            Guid.Parse("10000000-0000-0000-0000-000000000010"),
            Guid.Parse("20000000-0000-0000-0000-000000000001"),
            "AI", "retrieval", "completed", new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero)) with
        {
            SelectedEvidence = [new SparkySelectedKnowledgeEvidence(
                "opwiki-faq-l4", 4, "opwiki", "A bounded retrieved passage.")]
        };
        var invalidLanguage = valid with
        {
            SelectedEvidence = [valid.SelectedEvidence![0] with { LanguageId = 5 }]
        };
        var invalidSize = valid with
        {
            SelectedEvidence = [valid.SelectedEvidence![0] with { Text = new string('x', 1601) }]
        };
        var invalidAuthority = valid with
        {
            SelectedEvidence = [valid.SelectedEvidence![0] with { Authority = "untrusted" }]
        };
        var invalidNullText = valid with
        {
            SelectedEvidence = [valid.SelectedEvidence![0] with { Text = null! }]
        };
        var invalidEmptyText = valid with
        {
            SelectedEvidence = [valid.SelectedEvidence![0] with { Text = string.Empty }]
        };

        Assert.True(SparkyTraceEventValidator.IsValidStoreEvent(valid));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidLanguage));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidSize));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidAuthority));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidNullText));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidEmptyText));
    }

    [Fact]
    public void Route_and_resolver_diagnostics_are_typed_and_bounded()
    {
        var valid = new SparkyTraceEvent(
            Guid.Parse("10000000-0000-0000-0000-000000000011"),
            Guid.Parse("20000000-0000-0000-0000-000000000001"),
            "AI", "interpretation", "completed", new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero)) with
        {
            RouteDecision = new SparkyRouteDecisionDiagnostics("route_alias", "literal_alias_match", "T3 sensor amplifier"),
            ResolverDiagnostics = new SparkyResolverDiagnostics(
                "robot_stats", "robot", "resolved", null,
                [new SparkyResolverEntityReference("def_weasel", "Weasel")])
        };

        var invalidDecisionSource = valid with
        {
            RouteDecision = valid.RouteDecision! with { DecisionSource = "player_text" }
        };
        var invalidReason = valid with
        {
            RouteDecision = valid.RouteDecision! with { ReasonCode = "arbitrary explanation" }
        };
        var oversizedAlias = valid with
        {
            RouteDecision = valid.RouteDecision! with { MatchedAliasPhrase = new string('a', 81) }
        };
        var invalidEntityKind = valid with
        {
            ResolverDiagnostics = valid.ResolverDiagnostics! with { EntityKind = "account" }
        };
        var invalidOutcome = valid with
        {
            ResolverDiagnostics = valid.ResolverDiagnostics! with { OutcomeCode = "maybe" }
        };
        var tooManyReferences = valid with
        {
            ResolverDiagnostics = valid.ResolverDiagnostics! with
            {
                References = Enumerable.Range(0, 9)
                    .Select(index => new SparkyResolverEntityReference($"def_{index}", $"Robot {index}"))
                    .ToArray()
            }
        };
        var oversizedCanonicalName = valid with
        {
            ResolverDiagnostics = valid.ResolverDiagnostics! with
            {
                References = [new SparkyResolverEntityReference(new string('a', 129), "A name")]
            }
        };

        Assert.True(SparkyTraceEventValidator.IsValidStoreEvent(valid));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidDecisionSource));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidReason));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(oversizedAlias));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidEntityKind));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(invalidOutcome));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(tooManyReferences));
        Assert.False(SparkyTraceEventValidator.IsValidStoreEvent(oversizedCanonicalName));
    }

    private static SparkyTraceEventRequest Event(string eventId, string source, string stage, string outcome) => new(
        Guid.Parse(eventId),
        Guid.Parse("20000000-0000-0000-0000-000000000001"),
        source,
        stage,
        outcome,
        new DateTimeOffset(2026, 10, 14, 12, 0, 0, TimeSpan.Zero),
        ElapsedMilliseconds: 10,
        DetailCode: "ok");
}
