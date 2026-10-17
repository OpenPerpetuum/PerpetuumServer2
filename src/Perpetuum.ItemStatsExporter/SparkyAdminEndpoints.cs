using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;

namespace Perpetuum.ItemStatsExporter;

internal static class SparkyAdminEndpoints
{
    private const string AdminApiPath = "/admin/api";

    public static void Map(
        WebApplication app,
        SparkyAdminAuthentication authentication,
        SparkyTraceStore? traceStore,
        SparkyServiceOptions options,
        SparkyKnowledgeBundle bundle,
        SparkyTunnelStatusRegistry tunnelStatuses,
        SparkyProfileManager profileManager,
        SparkyReplayService replayService,
        SparkyLiveKnowledgeCatalog? liveKnowledgeCatalog = null,
        SparkyTraceReviewService? traceReviewService = null)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(AdminApiPath))
            {
                context.Response.Headers.CacheControl = "no-store";
                long maximumBodyBytes = context.Request.Path.Equals("/admin/api/bundles", StringComparison.OrdinalIgnoreCase)
                    ? SparkyBundleCatalog.DefaultMaximumBytes
                    : 64 * 1024;
                var bodySizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
                if (bodySizeFeature is { IsReadOnly: false })
                    bodySizeFeature.MaxRequestBodySize = maximumBodyBytes;
                if (context.Request.ContentLength > maximumBodyBytes)
                {
                    context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                    await context.Response.WriteAsJsonAsync(new SparkyApiError("request_too_large"), context.RequestAborted)
                        .ConfigureAwait(false);
                    return;
                }
                if (!authentication.IsAuthorized(context.Request.Headers.Authorization))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new SparkyApiError("unauthorized"), context.RequestAborted)
                        .ConfigureAwait(false);
                    return;
                }
            }

            await next(context).ConfigureAwait(false);
        });

        app.MapGet("/", () => Results.Redirect("/sparky-admin/"));
        app.MapGet("/admin/api/health", () => Results.Json(new
        {
            status = "ok",
            bundleVersion = profileManager.TryGetSnapshot(SparkyApiProfile.Dev, out var activeDev)
                ? activeDev.BundleVersion[..Math.Min(activeDev.BundleVersion.Length, 16)]
                : bundle.Manifest.BundleVersion[..Math.Min(bundle.Manifest.BundleVersion.Length, 16)],
            modelId = profileManager.TryGetSnapshot(SparkyApiProfile.Dev, out var devModel)
                ? devModel.Configuration.ModelId
                : options.ModelId,
            traceStoreAvailable = traceStore is not null,
            traceContentCapture = new
            {
                dev = profileManager.TryGetSnapshot(SparkyApiProfile.Dev, out var devSnapshot)
                    ? devSnapshot.Configuration.CaptureContent
                    : false,
                live = profileManager.TryGetSnapshot(SparkyApiProfile.Live, out var liveSnapshot)
                    ? liveSnapshot.Configuration.CaptureContent
                    : false
            },
            tunnels = tunnelStatuses.GetSnapshot(),
            profiles = profileManager.GetSummaries()
        }));

        app.MapGet("/admin/api/profiles", () => Results.Json(profileManager.GetSummaries()));
        app.MapGet("/admin/api/glossary", () => Results.Json(SparkyAdminGlossary.GetEntries()));

        app.MapGet("/admin/api/knowledge", async (HttpContext context) =>
        {
            if (!TryReadKnowledgeSearch(context.Request.Query, out var profile, out var request))
                return Results.Json(new SparkyApiError("invalid_knowledge_query"), statusCode: StatusCodes.Status400BadRequest);

            try
            {
                var snapshot = await ResolveKnowledgeSnapshotAsync(profileManager, profile, request.RevisionId, context.RequestAborted)
                    .ConfigureAwait(false);
                if (snapshot is null)
                    return Results.NotFound(new SparkyApiError("knowledge_revision_not_found"));

                var page = SparkyKnowledgeExplorer.Search(snapshot.Bundle, request.Query, request.Kind,
                    request.LanguageId, request.Offset, request.Limit);
                return Results.Json(new
                {
                    profile = profile.ToString(),
                    revisionId = snapshot.RevisionId,
                    bundleVersion = snapshot.BundleVersion,
                    revisionKind = GetKnowledgeRevisionKind(profileManager, profile, snapshot.RevisionId),
                    knowledgeOverlays = snapshot.Configuration.KnowledgeOverlays ?? [],
                    supportedLanguages = snapshot.Bundle.Languages.Select(language => new { languageId = language.LanguageId, name = language.DisplayName }),
                    page
                });
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (InvalidDataException)
            {
                return Results.Json(new SparkyApiError("invalid_knowledge_query"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("profile_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/knowledge/{recordKind}/{canonicalKey}", async (
            string recordKind,
            string canonicalKey,
            HttpContext context) =>
        {
            if (!SparkyKnowledgeExplorer.IsAllowedRecordKind(recordKind) || recordKind == "all" ||
                !TryReadKnowledgeSelection(context.Request.Query, out var profile, out var revisionId, out var languageId))
                return Results.Json(new SparkyApiError("invalid_knowledge_query"), statusCode: StatusCodes.Status400BadRequest);

            try
            {
                var snapshot = await ResolveKnowledgeSnapshotAsync(profileManager, profile, revisionId, context.RequestAborted)
                    .ConfigureAwait(false);
                if (snapshot is null)
                    return Results.NotFound(new SparkyApiError("knowledge_revision_not_found"));
                if (languageId is int selectedLanguage && !snapshot.Bundle.Languages.Any(language => language.LanguageId == selectedLanguage))
                    return Results.Json(new SparkyApiError("invalid_knowledge_query"), statusCode: StatusCodes.Status400BadRequest);

                var record = SparkyKnowledgeExplorer.GetRecord(snapshot.Bundle, recordKind, canonicalKey, languageId);
                return record is null
                    ? Results.NotFound(new SparkyApiError("knowledge_record_not_found"))
                    : Results.Json(new
                    {
                        profile = profile.ToString(),
                        revisionId = snapshot.RevisionId,
                        bundleVersion = snapshot.BundleVersion,
                        revisionKind = GetKnowledgeRevisionKind(profileManager, profile, snapshot.RevisionId),
                        knowledgeOverlays = snapshot.Configuration.KnowledgeOverlays ?? [],
                        record
                    });
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch
            {
                return Results.Json(new SparkyApiError("profile_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/live-knowledge/status", (HttpContext context) =>
        {
            if (!TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            if (liveKnowledgeCatalog is null)
                return Results.Json(new SparkyApiError("live_knowledge_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);

            int maximumAgeMinutes = profileManager.TryGetSnapshot(environment, out var snapshot)
                ? snapshot.Configuration.LiveKnowledge?.CurrentSnapshotMaxAgeMinutes ?? 15
                : 15;
            var view = liveKnowledgeCatalog.GetReadView(
                environment,
                DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(maximumAgeMinutes));
            return Results.Json(new
            {
                environment = environment.ToString(),
                view.Diagnostics.Provider,
                view.Diagnostics.SchemaVersion,
                view.Diagnostics.ContentHash,
                view.Diagnostics.CaptureAgeMinutes,
                view.Diagnostics.Freshness,
                view.Diagnostics.CompletedSeasonCount,
                capturedAtUtc = view.State?.Current?.CapturedAtUtc,
                latestFinalizedAtUtc = view.State?.FinalizedSeasons
                    .OrderByDescending(record => record.CapturedAtUtc)
                    .Select(record => (DateTimeOffset?)record.CapturedAtUtc)
                    .FirstOrDefault()
            });
        });

        app.MapGet("/admin/api/profiles/{profile}", async (string profile, HttpContext context) =>
        {
            if (!TryParseProfile(profile, out var selectedProfile))
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                return Results.Json(await profileManager.GetDetailsAsync(selectedProfile, context.RequestAborted).ConfigureAwait(false));
            }
            catch
            {
                return Results.Json(new SparkyApiError("profile_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPut("/admin/api/profiles/{profile}/draft", async (
            string profile,
            SparkyProfileDraftRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!TryParseProfile(profile, out var selectedProfile) || request.Configuration is null)
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            var result = await profileManager.SaveDraftAsync(
                selectedProfile,
                request.Configuration,
                request.Reason,
                context.RequestAborted).ConfigureAwait(false);
            return ToOperationResult(result);
        });

        app.MapPost("/admin/api/profiles/{profile}/validate", (
            string profile,
            SparkyProfileDraft configuration) =>
        {
            if (!TryParseProfile(profile, out var selectedProfile))
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            var errors = profileManager.Validate(selectedProfile, configuration);
            return Results.Json(new { valid = errors.Count == 0, errors });
        });

        app.MapPost("/admin/api/profiles/{profile}/activate", async (
            string profile,
            SparkyProfileActivationRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!TryParseProfile(profile, out var selectedProfile) || string.IsNullOrWhiteSpace(request.RevisionId))
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            var result = await profileManager.ActivateAsync(
                selectedProfile,
                request.RevisionId,
                request.Reason,
                context.RequestAborted).ConfigureAwait(false);
            return ToOperationResult(result);
        });

        app.MapPost("/admin/api/profiles/live/promote", async (
            SparkyProfilePromotionRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (string.IsNullOrWhiteSpace(request.SourceRevisionId))
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            var result = await profileManager.PromoteDevToLiveAsync(
                request.SourceRevisionId,
                request.Reason,
                context.RequestAborted).ConfigureAwait(false);
            return ToOperationResult(result);
        });

        app.MapPost("/admin/api/profiles/{profile}/rollback", async (
            string profile,
            SparkyProfileRollbackRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!TryParseProfile(profile, out var selectedProfile))
                return Results.Json(new SparkyApiError("invalid_profile"), statusCode: StatusCodes.Status400BadRequest);
            return ToOperationResult(await profileManager.RollbackAsync(
                selectedProfile, request.Reason, context.RequestAborted).ConfigureAwait(false));
        });

        app.MapGet("/admin/api/bundles", () => Results.Json(profileManager.GetBundles()));
        app.MapPost("/admin/api/bundles", async (HttpContext context) =>
        {
            if (!IsJsonRequest(context.Request.ContentType) || context.Request.ContentLength > SparkyBundleCatalog.DefaultMaximumBytes)
                return Results.Json(new SparkyApiError("invalid_bundle_upload"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                SparkyBundleInfo bundleInfo = await profileManager.StageBundleAsync(context.Request.Body, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(bundleInfo, statusCode: StatusCodes.Status201Created);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (InvalidDataException)
            {
                return Results.Json(new SparkyApiError("invalid_bundle_upload"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("bundle_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/traces", async (HttpContext context) =>
        {
            if (traceStore is null)
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryReadTraceQuery(context.Request.Query, out var query))
            {
                return Results.Json(new SparkyApiError("invalid_trace_query"), statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var traces = await traceStore.QueryTracesAsync(query, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(traces);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (ArgumentException)
            {
                return Results.Json(new SparkyApiError("invalid_trace_query"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/reviews/preview", async (SparkyTraceReviewFilter filter, HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (filter is null)
                return Results.Json(new SparkyApiError("invalid_review_filter"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var preview = traceReviewService is null
                    ? await traceStore.PreviewTraceReviewAsync(filter, context.RequestAborted).ConfigureAwait(false)
                    : await traceReviewService.PreviewAsync(filter, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(preview);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (ArgumentException)
            {
                return Results.Json(new SparkyApiError("invalid_review_filter"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        if (traceReviewService is not null)
        {
            app.MapGet("/admin/api/reviews", async (HttpContext context) =>
            {
                if (!TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_query"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.GetRunsAsync(environment, cancellationToken: context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPost("/admin/api/reviews", async (SparkyTraceReviewStartRequest request, HttpContext context) =>
            {
                if (request is null)
                    return Results.Json(new SparkyApiError("invalid_review_request"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.StartAsync(request, context.RequestAborted).ConfigureAwait(false), statusCode: StatusCodes.Status202Accepted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (InvalidOperationException exception)
                {
                    string error = exception.Message.Contains("Dev profile", StringComparison.OrdinalIgnoreCase)
                        ? "dev_profile_unavailable"
                        : "review_conflict";
                    return Results.Json(new SparkyApiError(error), statusCode: StatusCodes.Status409Conflict);
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("trace_not_found"));
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_request"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapGet("/admin/api/reviews/{runId:guid}", async (Guid runId, HttpContext context) =>
            {
                if (!TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_query"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    var details = await traceReviewService.GetRunAsync(runId, environment, context.RequestAborted).ConfigureAwait(false);
                    return details is null ? Results.NotFound(new SparkyApiError("review_run_not_found")) : Results.Json(details);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapGet("/admin/api/reviews/{runId:guid}/candidates", async (Guid runId, HttpContext context) =>
            {
                if (!TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_query"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.GetRunCandidatesAsync(runId, environment, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_run_not_found"));
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPost("/admin/api/reviews/{runId:guid}/cancel", async (Guid runId, HttpContext context) =>
            {
                if (!TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_query"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    await traceReviewService.CancelAsync(runId, environment, context.RequestAborted).ConfigureAwait(false);
                    return Results.Json(new { cancelled = true });
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_run_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_run_not_cancellable"), statusCode: StatusCodes.Status409Conflict);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPost("/admin/api/reviews/{runId:guid}/resume", async (Guid runId, HttpContext context) =>
            {
                if (!TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_query"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.ResumeAsync(runId, environment, context.RequestAborted).ConfigureAwait(false), statusCode: StatusCodes.Status202Accepted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_run_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_run_not_resumable"), statusCode: StatusCodes.Status409Conflict);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPut("/admin/api/reviews/{runId:guid}/groups/membership", async (
                Guid runId,
                SparkyTraceReviewMembershipRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_membership"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.UpdateGroupMembershipAsync(runId, environment, request, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_run_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_membership_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_membership"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapGet("/admin/api/reviews/{runId:guid}/groups/{groupId:guid}/candidates", async (
                Guid runId,
                Guid groupId,
                HttpContext context) =>
            {
                if (!TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_query"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.GetCandidatesAsync(runId, groupId, environment, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_candidate_scope_not_found"));
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPut("/admin/api/reviews/{runId:guid}/groups/{groupId:guid}/candidates/{candidateId:guid}/patch", async (
                Guid runId,
                Guid groupId,
                Guid candidateId,
                SparkyReviewCandidateEditRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_candidate"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.EditCandidateAsync(runId, groupId, candidateId, environment, request, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_candidate_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_candidate_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_candidate_patch"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPut("/admin/api/reviews/{runId:guid}/groups/{groupId:guid}/candidates/{candidateId:guid}/expectations", async (
                Guid runId,
                Guid groupId,
                Guid candidateId,
                SparkyReviewCandidateExpectationRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_candidate_expectations"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.SetCandidateExpectationsAsync(runId, groupId, candidateId, environment, request, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_candidate_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_candidate_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_candidate_expectations"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPost("/admin/api/reviews/{runId:guid}/groups/{groupId:guid}/candidates/{candidateId:guid}/replay", async (
                Guid runId,
                Guid groupId,
                Guid candidateId,
                SparkyReviewCandidateReplayRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_candidate_replay"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.RunCandidateReplayAsync(
                        runId, groupId, candidateId, environment, request, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_candidate_not_found"));
                }
                catch (InvalidOperationException exception) when (exception.Message == "review_replay_unavailable")
                {
                    return Results.Json(new SparkyApiError("review_replay_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_candidate_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_candidate_replay"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch (InvalidDataException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_candidate_replay"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPut("/admin/api/reviews/{runId:guid}/groups/{groupId:guid}/candidates/{candidateId:guid}/checklist", async (
                Guid runId,
                Guid groupId,
                Guid candidateId,
                SparkyReviewChecklistVerdictRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_checklist_verdict"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.SetChecklistVerdictAsync(
                        runId, groupId, candidateId, environment, request, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_checklist_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_candidate_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_checklist_verdict"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPost("/admin/api/reviews/{runId:guid}/apply", async (
                Guid runId,
                SparkyReviewCandidateApplyRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_candidate_apply"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    SparkyReviewCandidateApplyResult result = await traceReviewService.ApplyCandidatesAsync(
                        runId, environment, request, context.RequestAborted).ConfigureAwait(false);
                    return Results.Json(result, statusCode: result.Applied ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_candidate_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_candidate_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_candidate_apply"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });

            app.MapPost("/admin/api/reviews/{runId:guid}/groups/{groupId:guid}/candidates/{candidateId:guid}/decision", async (
                Guid runId,
                Guid groupId,
                Guid candidateId,
                SparkyReviewCandidateDecisionRequest request,
                HttpContext context) =>
            {
                if (request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                    return Results.Json(new SparkyApiError("invalid_review_candidate_decision"), statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    return Results.Json(await traceReviewService.DecideCandidateAsync(runId, groupId, candidateId, environment, request, context.RequestAborted).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return Results.Empty;
                }
                catch (KeyNotFoundException)
                {
                    return Results.NotFound(new SparkyApiError("review_candidate_not_found"));
                }
                catch (InvalidOperationException)
                {
                    return Results.Json(new SparkyApiError("review_candidate_conflict"), statusCode: StatusCodes.Status409Conflict);
                }
                catch (ArgumentException)
                {
                    return Results.Json(new SparkyApiError("invalid_review_candidate_decision"), statusCode: StatusCodes.Status400BadRequest);
                }
                catch
                {
                    return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            });
        }

        app.MapPost("/admin/api/traces/{requestId:guid}/review-status", async (
            Guid requestId,
            SparkyTraceReviewStatusRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (requestId == Guid.Empty || request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_review_status"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var change = new SparkyTraceReviewStatusChange(environment, requestId, request.Status, Note: request.Note);
                var audit = traceReviewService is null
                    ? await traceStore.SetTraceReviewStatusAsync(change, context.RequestAborted).ConfigureAwait(false)
                    : await traceReviewService.SetTraceStatusAsync(change, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(audit);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new SparkyApiError("trace_not_found"));
            }
            catch (ArgumentException)
            {
                return Results.Json(new SparkyApiError("invalid_review_status"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/traces/{requestId:guid}", async (Guid requestId, HttpContext context) =>
        {
            if (traceStore is null)
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryReadEnvironment(context.Request.Query, out var environment))
            {
                return Results.Json(new SparkyApiError("invalid_trace_query"), statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var trace = await traceStore.GetTraceAsync(requestId, environment, context.RequestAborted).ConfigureAwait(false);
                if (trace is null)
                {
                    return Results.NotFound(new SparkyApiError("trace_not_found"));
                }

                var labels = await traceStore.GetFeedbackLabelsAsync(requestId, environment, context.RequestAborted).ConfigureAwait(false);
                bool contentAvailable = trace.Events.Any(traceEvent =>
                    traceEvent.Question is not null || traceEvent.Answer is not null ||
                    traceEvent.SearchQuery is not null || traceEvent.ContextTurns is { Count: > 0 } ||
                    traceEvent.ContextSummary is not null || traceEvent.SelectedEvidence is { Count: > 0 } ||
                    traceEvent.RouteDecision?.MatchedAliasPhrase is not null ||
                    traceEvent.ResolverDiagnostics?.References is { Count: > 0 });
                SparkyDecisionPath decisionPath = SparkyDecisionPathBuilder.Build(trace, contentAvailable);
                return Results.Json(new { trace, labels, decisionPath });
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/traces/{requestId:guid}/feedback", async (
            Guid requestId,
            SparkyTraceFeedbackRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (requestId == Guid.Empty || !TryReadEnvironment(context.Request.Query, out var environment) ||
                !SparkyTraceEventValidator.IsAllowedFeedbackLabel(request.Label))
                return Results.Json(new SparkyApiError("invalid_feedback"), statusCode: StatusCodes.Status400BadRequest);
            var feedback = new SparkyTraceFeedback(Guid.NewGuid(), requestId, request.Label, request.Note, DateTimeOffset.UtcNow);
            if (!SparkyTraceEventValidator.IsValidFeedback(feedback))
                return Results.Json(new SparkyApiError("invalid_feedback"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                bool saved = await traceStore.AddFeedbackAsync(feedback, environment, context.RequestAborted).ConfigureAwait(false);
                return saved
                    ? Results.Json(new { saved = true, feedbackId = feedback.FeedbackId })
                    : Results.NotFound(new SparkyApiError("trace_not_found"));
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/evaluations", async (SparkyEvaluationExampleRequest request, HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!TryReadEnvironment(context.Request.Query, out var environment) ||
                !SparkyEvaluationValidator.TryValidate(request, out _))
                return Results.Json(new SparkyApiError("invalid_evaluation"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var example = await traceStore.CreateEvaluationExampleAsync(
                    request.RequestId, environment, request.ExpectedIntent, request.ExpectedProperties,
                    context.RequestAborted, request.Turns, request.Note)
                    .ConfigureAwait(false);
                return example is null
                    ? Results.Json(new SparkyApiError("captured_question_required"), statusCode: StatusCodes.Status409Conflict)
                    : Results.Json(example, statusCode: StatusCodes.Status201Created);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (InvalidDataException)
            {
                return Results.Json(new SparkyApiError("invalid_evaluation"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/evaluations", async (HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_trace_query"), statusCode: StatusCodes.Status400BadRequest);
            int limit = 100;
            if (context.Request.Query.TryGetValue("limit", out var limitText) &&
                (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 100))
                return Results.Json(new SparkyApiError("invalid_trace_query"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                return Results.Json(await traceStore.GetEvaluationExamplesAsync(environment, limit, context.RequestAborted).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/evaluations/{exampleId:guid}/golden", async (
            Guid exampleId,
            SparkyGoldenActionRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (exampleId == Guid.Empty || request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var revision = await traceStore.MarkEvaluationGoldenAsync(
                    exampleId, environment, request.Reason, cancellationToken: context.RequestAborted).ConfigureAwait(false);
                return Results.Json(revision);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new SparkyApiError("evaluation_not_found"));
            }
            catch (ArgumentException)
            {
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/evaluations/{exampleId:guid}/golden/unmark", async (
            Guid exampleId,
            SparkyGoldenActionRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (exampleId == Guid.Empty || request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                bool removed = await traceStore.UnmarkEvaluationGoldenAsync(
                    exampleId, environment, request.Reason, cancellationToken: context.RequestAborted).ConfigureAwait(false);
                return removed ? Results.Json(new { removed = true }) : Results.NotFound(new SparkyApiError("golden_case_not_found"));
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (ArgumentException)
            {
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/evaluations/{exampleId:guid}/golden-revisions", async (
            Guid exampleId,
            SparkyGoldenRevisionRequest request,
            HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (exampleId == Guid.Empty || request is null || !TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var revision = await traceStore.CreateGoldenSuccessorAsync(
                    exampleId, environment, request.Expectation, request.Reason,
                    cancellationToken: context.RequestAborted).ConfigureAwait(false);
                return Results.Json(revision, statusCode: StatusCodes.Status201Created);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new SparkyApiError("evaluation_not_found"));
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new SparkyApiError("golden_revision_conflict"));
            }
            catch (ArgumentException)
            {
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/evaluations/{exampleId:guid}/golden-history", async (Guid exampleId, HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (exampleId == Guid.Empty || !TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_golden_case"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var history = await traceStore.GetGoldenRevisionHistoryForExampleAsync(exampleId, environment, context.RequestAborted).ConfigureAwait(false);
                return history.Count == 0 ? Results.NotFound(new SparkyApiError("golden_case_not_found")) : Results.Json(history);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/admin/api/replays", async (SparkyReplayRequest request, HttpContext context) =>
        {
            try
            {
                var replay = await replayService.RunAsync(request, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(replay, statusCode: StatusCodes.Status201Created);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (InvalidDataException exception)
            {
                string code = exception.Message == "draft_not_found" ? "draft_not_found" : "invalid_replay";
                return Results.Json(new SparkyApiError(code), statusCode: code == "draft_not_found" ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception)
            {
                return exception.Message switch
                {
                    "profile_disabled" => Results.Json(new SparkyApiError("profile_disabled"), statusCode: StatusCodes.Status409Conflict),
                    "replay_busy" => Results.Json(new SparkyApiError("replay_busy"), statusCode: StatusCodes.Status429TooManyRequests),
                    "trace_storage_unavailable" => Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable),
                    _ => Results.Json(new SparkyApiError("replay_failed"), statusCode: StatusCodes.Status503ServiceUnavailable)
                };
            }
            catch
            {
                return Results.Json(new SparkyApiError("replay_failed"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/replays/{replayId:guid}", async (Guid replayId, HttpContext context) =>
        {
            if (replayId == Guid.Empty || !TryReadEnvironment(context.Request.Query, out var environment))
                return Results.Json(new SparkyApiError("invalid_replay"), statusCode: StatusCodes.Status400BadRequest);
            var replay = await replayService.GetAsync(replayId, environment, context.RequestAborted).ConfigureAwait(false);
            return replay is null ? Results.NotFound(new SparkyApiError("replay_not_found")) : Results.Json(replay);
        });

        app.MapGet("/admin/api/traces/{requestId:guid}/export", async (Guid requestId, HttpContext context) =>
        {
            if (traceStore is null)
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!TryReadEnvironment(context.Request.Query, out var environment) ||
                !bool.TryParse(context.Request.Query["includeContent"].FirstOrDefault() ?? "false", out bool includeContent))
                return Results.Json(new SparkyApiError("invalid_trace_query"), statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var timeline = await traceStore.GetTraceAsync(requestId, environment, context.RequestAborted).ConfigureAwait(false);
                if (timeline is null)
                    return Results.NotFound(new SparkyApiError("trace_not_found"));
                var labels = await traceStore.GetFeedbackLabelsAsync(requestId, environment, context.RequestAborted).ConfigureAwait(false);
                string json = SparkyDiagnosticExporter.Serialize(timeline, labels, includeContent);
                return Results.Content(json, "application/json; charset=utf-8");
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty;
            }
            catch (InvalidDataException)
            {
                return Results.Json(new SparkyApiError("export_too_large"), statusCode: StatusCodes.Status413PayloadTooLarge);
            }
            catch
            {
                return Results.Json(new SparkyApiError("trace_storage_unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/admin/api/tunnels", () => Results.Json(tunnelStatuses.GetSnapshot()));

        string webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot", "sparky-admin");
        if (Directory.Exists(webRoot))
        {
            var provider = new PhysicalFileProvider(webRoot);
            app.Lifetime.ApplicationStopped.Register(provider.Dispose);
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = provider,
                RequestPath = "/sparky-admin"
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = provider,
                RequestPath = "/sparky-admin"
            });
        }
    }

    private static bool TryReadTraceQuery(
        IQueryCollection values,
        out SparkyTraceQuery query)
    {
        query = new SparkyTraceQuery(SparkyApiProfile.Dev);
        if (!TryReadEnvironment(values, out var environment) ||
            !TryReadUtc(values, "fromUtc", out var fromUtc) ||
            !TryReadUtc(values, "toUtc", out var toUtc) ||
            !TryReadOptional(values, "source", source => SparkyTraceEventValidator.IsAllowedSource(source, allowAiSource: true), out var source) ||
            !TryReadOptional(values, "status", SparkyTraceEventValidator.IsAllowedOutcome, out var outcome) ||
            !TryReadOptional(values, "label", SparkyTraceEventValidator.IsAllowedFeedbackLabel, out var label) ||
            !TryReadReviewStatuses(values, out var reviewStatuses))
        {
            return false;
        }

        if (fromUtc > toUtc)
        {
            return false;
        }

        int limit = 50;
        if (values.TryGetValue("limit", out var limitValue) &&
            (!int.TryParse(limitValue, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 100))
        {
            return false;
        }

        query = new SparkyTraceQuery(environment, fromUtc, toUtc, source, outcome, limit, label, reviewStatuses);
        return true;
    }

    private static bool TryReadReviewStatuses(IQueryCollection values, out IReadOnlyList<SparkyReviewStatus>? statuses)
    {
        statuses = null;
        if (!values.TryGetValue("reviewStatus", out var rawValues))
            return true;
        if (rawValues.Count is < 1 or > 4)
            return false;

        var parsed = new List<SparkyReviewStatus>(rawValues.Count);
        foreach (string? value in rawValues)
        {
            if (string.IsNullOrWhiteSpace(value) || !Enum.TryParse(value, ignoreCase: true, out SparkyReviewStatus status) ||
                !Enum.IsDefined(status) || parsed.Contains(status))
                return false;
            parsed.Add(status);
        }
        statuses = parsed;
        return true;
    }

    private static bool TryParseProfile(string value, out SparkyApiProfile profile) =>
        Enum.TryParse(value, ignoreCase: true, out profile) && Enum.IsDefined(profile);

    private static async Task<SparkyProfileSnapshot?> ResolveKnowledgeSnapshotAsync(
        SparkyProfileManager profileManager,
        SparkyApiProfile profile,
        string? requestedRevisionId,
        CancellationToken cancellationToken)
    {
        var summary = profileManager.GetSummaries().Single(candidate => candidate.Profile == profile.ToString());
        if (!summary.Enabled)
            return null;

        string? revisionId = requestedRevisionId ?? summary.ActiveRevisionId ?? summary.DraftRevisionId;
        return string.IsNullOrWhiteSpace(revisionId)
            ? null
            : await profileManager.GetRevisionSnapshotAsync(profile, revisionId, cancellationToken).ConfigureAwait(false);
    }

    private static string GetKnowledgeRevisionKind(SparkyProfileManager profileManager, SparkyApiProfile profile, string revisionId)
    {
        var summary = profileManager.GetSummaries().Single(candidate => candidate.Profile == profile.ToString());
        return revisionId == summary.DraftRevisionId ? "draft" :
            revisionId == summary.ActiveRevisionId ? "active" : "historical";
    }

    private static bool TryReadKnowledgeSelection(
        IQueryCollection values,
        out SparkyApiProfile profile,
        out string? revisionId,
        out int? languageId)
    {
        profile = SparkyApiProfile.Dev;
        revisionId = null;
        languageId = null;
        if (!TryReadEnvironment(values, out profile))
            return false;
        if (values.TryGetValue("revisionId", out var rawRevision))
        {
            revisionId = rawRevision.ToString();
            if (revisionId.Length is < 1 or > 128 || revisionId.Any(char.IsControl) || revisionId != revisionId.Trim())
                return false;
        }
        if (values.TryGetValue("languageId", out var rawLanguage))
        {
            if (!int.TryParse(rawLanguage.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsedLanguage))
                return false;
            languageId = parsedLanguage;
        }
        return true;
    }

    private static bool TryReadKnowledgeSearch(
        IQueryCollection values,
        out SparkyApiProfile profile,
        out SparkyKnowledgeSearchRequest request)
    {
        request = new SparkyKnowledgeSearchRequest("", "all", null, 0, 50, null);
        if (!TryReadKnowledgeSelection(values, out profile, out var revisionId, out var languageId))
            return false;

        string query = values.TryGetValue("query", out var rawQuery) ? rawQuery.ToString() : string.Empty;
        string rawKind = values.TryGetValue("kind", out var rawKindValue) ? rawKindValue.ToString() : "all";
        string? kind = new[] { "all", "item", "recipe", "robot", "robotModule", "npc", "npcLoot", "acquisitionSource", "passage", "dictionary" }
            .FirstOrDefault(candidate => string.Equals(candidate, rawKind, StringComparison.OrdinalIgnoreCase));
        int offset = 0;
        int limit = 50;
        if (query.Length > SparkyKnowledgeExplorer.MaximumQueryCharacters || kind is null ||
            (values.TryGetValue("offset", out var rawOffset) &&
             !int.TryParse(rawOffset.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out offset)) ||
            (values.TryGetValue("limit", out var rawLimit) &&
             !int.TryParse(rawLimit.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out limit)) ||
            offset is < 0 or > SparkyKnowledgeExplorer.MaximumOffset || limit is < 1 or > SparkyKnowledgeExplorer.MaximumPageSize)
            return false;

        request = new SparkyKnowledgeSearchRequest(query, kind, languageId, offset, limit, revisionId);
        return true;
    }

    private sealed record SparkyKnowledgeSearchRequest(
        string Query,
        string Kind,
        int? LanguageId,
        int Offset,
        int Limit,
        string? RevisionId);

    private static IResult ToOperationResult(SparkyProfileOperationResult result)
    {
        if (result.Success)
            return Results.Json(new { success = true, revisionId = result.RevisionId });
        if (result.Errors is { Count: > 0 })
            return Results.Json(new { success = false, revisionId = result.RevisionId, errors = result.Errors }, statusCode: StatusCodes.Status400BadRequest);
        return result.ErrorCode switch
        {
            "profile_disabled" or "live_requires_promotion" =>
                Results.Json(new SparkyApiError(result.ErrorCode), statusCode: StatusCodes.Status409Conflict),
            "draft_not_found" or "source_revision_not_found" or "no_rollback_revision" =>
                Results.Json(new SparkyApiError(result.ErrorCode), statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(new SparkyApiError(result.ErrorCode ?? "profile_operation_failed"), statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }

    private static bool IsJsonRequest(string? contentType) =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var parsed) &&
        string.Equals(parsed.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase);

    private static bool TryReadEnvironment(IQueryCollection values, out SparkyApiProfile environment)
    {
        environment = SparkyApiProfile.Dev;
        if (!values.TryGetValue("environment", out var rawValue))
        {
            return true;
        }

        return Enum.TryParse(rawValue.ToString(), ignoreCase: true, out environment) &&
               Enum.IsDefined(environment);
    }

    private static bool TryReadUtc(IQueryCollection values, string key, out DateTimeOffset? result)
    {
        result = null;
        if (!values.TryGetValue(key, out var rawValue))
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(rawValue.ToString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed) || parsed.Offset != TimeSpan.Zero)
        {
            return false;
        }

        result = parsed;
        return true;
    }

    private static bool TryReadOptional(
        IQueryCollection values,
        string key,
        Func<string, bool> isAllowed,
        out string? value)
    {
        value = null;
        if (!values.TryGetValue(key, out var rawValue))
        {
            return true;
        }

        string candidate = rawValue.ToString();
        if (candidate.Length is < 1 or > 64 || !isAllowed(candidate))
        {
            return false;
        }

        value = candidate;
        return true;
    }
}
