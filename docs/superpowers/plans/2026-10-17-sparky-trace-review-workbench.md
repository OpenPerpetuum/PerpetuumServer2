# Sparky Trace Review Workbench Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` to implement this plan task-by-task in the current checkout. Keep each task independently reviewable; run the focused test command before moving on.

**Goal:** Add an operator-triggered Sparky trace review workflow that diagnoses recurring failures, proposes bounded typed Dev-profile changes, and checks them against affected and golden evaluation cases before saving a Dev draft.

**Architecture:** Extend the existing SQLite trace/profile store with additive review and golden-case records. A single persisted background worker uses deterministic trace diagnostics and a local LM Studio analyzer to produce grouped findings and allowlisted candidate patches. Candidates are replayed against evaluation examples using an ephemeral profile snapshot, then merged through `SparkyProfileManager` only after operator approval; Live remains read-only.

**Tech Stack:** .NET 8, C# 12, ASP.NET Core minimal APIs, Microsoft.Data.Sqlite, local LM Studio HTTP API, static HTML/CSS/JavaScript Admin Panel, xUnit v3.

**Spec:** `docs/superpowers/specs/2026-10-17-sparky-trace-review-workbench-design.md`

## Global Constraints

- Use the existing local trace SQLite store and additive, forward-compatible migrations.
- Review runs are operator-triggered in v1; no scheduled automation.
- Run analysis only against the configured local LM Studio endpoint; no third-party service.
- There is one active automatic review run at a time in v1.
- Generate zero to three distinct candidates per failure group.
- Only the four typed patch types in the spec are eligible: route alias, canonical entity alias, supported retrieval setting, and bounded temperature/top-p setting.
- All automatic changes target Dev; no review action edits, activates, or promotes Live.
- No arbitrary code, shell commands, SQL, scripts, unrestricted regular expressions, or generated executable rules.
- No live database, game-server, game-chat, or Discord access during diagnosis or replay.
- Never send caller, account, character, Discord user, or channel IDs to the model or store them in candidate patches.
- Do not persist hidden model reasoning; obey existing capture and content-retention settings.
- Review work must not consume all player-facing inference capacity.
- Updating the Sparky service and command-line companion on AI is required; no Main/Live game-server binary, contract, database, or restart change is required.
- Do not commit unless the user explicitly asks; the worktree contains generated knowledge bundle snapshots that must remain untouched.

## Review Focus

1. **Trace text disabled or expired:** metadata-only review must not fabricate a content diagnosis or candidate. Test in `SparkyTraceReviewServiceTests` with content missing/cleared.
2. **Live trace versus changed Dev bundle/revision:** show both source and target versions, and block an incompatible canonical target or stale candidate. Test in `SparkyTraceReviewCandidateTests`.
3. **Prompt injection and malformed model JSON:** treat all player/source text as data; reject unknown, unsafe, or out-of-bounds patch fields. Test in `SparkyTraceReviewAnalyzerTests` and `SparkyTraceReviewPatchTests`.
4. **Service stop, cancel, retry, and duplicate assignment:** retain completed groups, mark active work interrupted, and prevent one trace from being claimed by two runs. Test in `SparkyTraceReviewStoreTests` and `SparkyTraceReviewWorkerTests`.
5. **Weak expectations or answer wording variance:** never count an unreviewed expectation as a pass and never fail solely on a phrasing difference; golden regressions block automated merge. Deterministic structured fields can be scored automatically; required/forbidden fact phrases remain an operator checklist unless a reliable structured assertion exists, and cannot by themselves create an automatic pass. Test in `SparkyTraceReviewReplayTests`.

---

## File Map

### Create

- `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewModels.cs` — bounded request/response records, review/run/candidate statuses, diagnosis groups, typed patch union, and golden revision records.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewPersistence.cs` — focused partial implementation of review/golden persistence over the trace store's existing SQLite connection.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewValidator.cs` — filter, state-transition, model-output, typed-patch, and candidate validation.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewAnalyzer.cs` — local LM Studio prompt, strict JSON parsing, and evidence-only diagnosis/candidate proposal interface.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewService.cs` — run creation, deterministic grouping, candidate lifecycle, expected-case confirmation, conflict handling, and Dev-draft application orchestration.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewWorker.cs` — one bounded hosted worker that claims persisted work, records progress, supports cancellation/resume, and yields inference capacity to interactive requests.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewStoreTests.cs` — SQLite migration, status, run, golden revision, and persistence tests.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewValidatorTests.cs` — bounded schemas and legal state transitions.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewAnalyzerTests.cs` — accepted JSON, injection-resistant input treatment, invalid output, timeout, and size limits.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewServiceTests.cs` — deterministic grouping, content availability, stale versions, candidate caps, and status behavior.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewPatchTests.cs` — typed patch validation, canonical target checks, merge behavior, and conflicts.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewReplayTests.cs` — ephemeral replay, expectation gates, golden-set selection, regression gate, and combined patch checks.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewWorkerTests.cs` — serialized processing, interruption/resume, cancellation, and interactive inference reservation.
- `src/Perpetuum.Tests/Unit/SparkyTraceReviewEndpointTests.cs` — admin authorization, request validation, lifecycle endpoints, and safe error responses.

### Modify

- `src/Perpetuum.ItemStatsExporter/SparkyTraceStore.cs` — make the store partial, initialize the additive review schema, expose the existing connection to the partial file, and keep current trace/evaluation/profile behavior compatible.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs` — add the backward-compatible golden flag to evaluation projections and status filter to trace queries.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceRetentionService.cs` — retain review metadata while respecting existing evaluation and captured-content retention.
- `src/Perpetuum.ItemStatsExporter/SparkyReplayService.cs` — share replay execution for persisted draft revisions and ephemeral candidate configurations; do not mutate profile state during candidate replay.
- `src/Perpetuum.ItemStatsExporter/SparkyProfileManager.cs` — expose a safe Dev base snapshot/configuration and save a merged candidate draft with stale-base validation and existing audit behavior.
- `src/Perpetuum.ItemStatsExporter/SparkyConcurrencyLimiter.cs` — reserve capacity for interactive requests and expose a single low-priority review slot.
- `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs` — add authenticated preview/run/status/golden/candidate/replay/apply endpoints on the existing admin listener only.
- `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs` — register the review analyzer, service, and hosted worker on the Admin Panel app, sharing the existing trace store, profile manager, replay service, and inference limiter.
- `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html` — add Trace Review filters, run list/detail, group editor, candidate diff, replay results, and status/golden controls.
- `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js` — load/submit review jobs, render progress and findings, edit group membership and expectations, compare candidates, and apply/reject/defer results using text-safe DOM operations.
- `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/styles.css` — style responsive review-run, group, candidate diff, and regression states consistently with the existing panel.
- `docs/codebase/ARCHITECTURE.md` — document persisted review jobs, local-model analysis, Dev-only candidate replay, and the inference-capacity boundary.
- `docs/superpowers/sparky-tuning-workbench-operations.md` — add the operator procedure for selecting traces, interpreting diagnosis, editing expectations, marking golden cases, reviewing variants, resuming jobs, applying Dev drafts, and promoting through the existing workflow.
- `src/Perpetuum.ItemStatsExporter/README.md` — update the AI service publish/deployment notes for the new Admin Panel workflow.

## Task 1: Add review contracts and additive SQLite persistence

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewModels.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewPersistence.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewStoreTests.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewValidatorTests.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceStore.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`

**Interfaces:**
- `SparkyTraceReviewFilter` carries profile, UTC range, source, outcome, feedback labels, statuses, and maximum trace count.
- `SparkyReviewStatus` is `New`, `InReview`, `Resolved`, or `Deferred`; absent legacy status rows project as `New`.
- `SparkyReviewRunStatus` is `Queued`, `Running`, `Interrupted`, `Completed`, `Cancelled`, or `Failed`.
- `SparkyReviewCandidateStatus` is `Proposed`, `NeedsExpectations`, `Validating`, `Validated`, `Regression`, `Blocked`, `Accepted`, `Rejected`, `Deferred`, or `Stale`.
- `ISparkyTraceReviewRepository` exposes bounded preview, atomic run creation/claim/progress, run/group/candidate reads and writes, status changes, and golden revision operations. `SparkyTraceStore` implements it using the same connection string and transaction conventions as its existing methods.
- `SparkyEvaluationExample` gains a trailing optional `IsGolden = false` projection field so existing JSON/API consumers deserialize safely.

- [x] **Step 1: Add failing store tests for legacy migration and status defaults.** Create a temporary SQLite database with only the pre-feature schema; initialize `SparkyTraceStore`; assert existing traces/evaluations still load and a trace with no review row projects as `New`.

- [x] **Step 2: Run the focused migration test and confirm it fails.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~SparkyTraceReviewStoreTests`

Expected: FAIL because review status and review-run persistence do not exist.

- [x] **Step 3: Add review records and additive schema.** Make `SparkyTraceStore` partial, call the new idempotent review-schema initializer from `InitializeSchema`, and create `TraceReviewStatus`, `TraceReviewStatusAudit`, `ReviewRun`, `ReviewGroup`, `ReviewCandidate`, and `GoldenEvaluationRevision` tables with profile-scoped keys, UTC timestamps, bounded JSON payloads, and the existing `Dev`/`Live` constraints.

- [x] **Step 4: Implement atomic status and run persistence.** Add transactions that claim selected traces as `InReview` only if they are not assigned to another active run; persist selected IDs and filters; commit each group/candidate result independently; mark a running run `Interrupted` during recovery; preserve completed group rows on cancellation/restart.

- [x] **Step 5: Add failing tests for duplicate claim, golden immutability, and recovery.** Assert a second run cannot claim a trace already assigned to an active run; golden revisions append a successor rather than overwriting prior expectations; and restart recovery preserves completed group data while changing `Running` to `Interrupted`.

- [x] **Step 6: Implement golden revision and recovery operations.** Promoting an evaluation creates golden revision 1; editing creates a new evaluation example and a linked incremented golden revision; automated job APIs cannot change golden rows; unmarking a golden case is an audited operator action.

- [x] **Step 7: Run storage/evaluation compatibility tests and inspect the additive migration against a legacy database.** The review validator tests are added in Task 4, where their typed candidate contract is implemented.

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyTraceReviewStoreTests|FullyQualifiedName~SparkyTraceReviewValidatorTests|FullyQualifiedName~SparkyTraceStoreTests|FullyQualifiedName~SparkyEvaluationValidatorTests"`

Expected: PASS; the test-created legacy DB opens without losing prior trace, profile, feedback, evaluation, or replay records.

## Task 2: Add review filters, trace status, and golden-case Admin APIs

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceStore.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewPersistence.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewEndpointTests.cs`
- Modify: `src/Perpetuum.Tests/Unit/SparkyAdminAuthenticationTests.cs` only if shared helpers are needed; otherwise keep all new endpoint tests in the new test file.

**Interfaces:**
- `GET /admin/api/traces` accepts the optional repeated `reviewStatus` filter; a missing status is treated as `New`.
- `POST /admin/api/traces/{requestId}/review-status?environment=Dev|Live` accepts an allowed status and an optional bounded note.
- `POST /admin/api/reviews/preview` returns bounded selectable trace references, counts by label/outcome, and captured-content/metadata-only counts without changing statuses; run creation accepts the operator's final selected trace IDs.
- `POST /admin/api/evaluations/{exampleId}/golden` and `POST /admin/api/evaluations/{exampleId}/golden/unmark` promote/unmark a reviewed example with an audit reason; edits create linked golden revisions.
- `POST /admin/api/evaluations/{exampleId}/golden-revisions` creates a reviewed successor evaluation linked to the prior golden revision; it never overwrites the prior version.

- [x] **Step 1: Add failing endpoint tests for unauthorized access, filter validation, preview, and status transitions.** Include invalid date order, unsupported status, mismatched profile, content-disabled trace, and valid status transitions.

- [x] **Step 2: Run the focused endpoint tests and confirm they fail.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~SparkyTraceReviewEndpointTests`

Expected: FAIL because the review routes and filter do not exist.


- [x] **Step 3: Implement strict query/body validation and Admin-only endpoints.** Keep every route under `/admin/api`, enforce profile/UTC/count/note limits before database access, and return the existing safe `SparkyApiError` shape for malformed input or unavailable storage.

- [x] **Step 4: Wire trace query filtering and golden revision API.** Keep feedback labels independent from status; return `New` for old traces; enforce audited golden promotion/unmark and immutable successor revisions.

- Status lifecycle: claiming a trace sets it to `InReview`; completing, cancelling, or interrupting a run does not resolve it. The operator must explicitly resolve, defer, or reopen it.

- [x] **Step 5: Run the focused endpoint, trace query, feedback, and evaluation tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyTraceReviewEndpointTests|FullyQualifiedName~SparkyTraceStoreTests|FullyQualifiedName~SparkyFeedbackTests|FullyQualifiedName~SparkyEvaluationValidatorTests|FullyQualifiedName~SparkyAdminAuthenticationTests"`

Expected: PASS; unauthenticated calls remain 401, invalid requests remain 400, and existing trace/evaluation endpoints remain compatible.

## Task 3: Implement durable diagnosis runs and grouped analysis

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewAnalyzer.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewService.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewWorker.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewModels.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewPersistence.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyConcurrencyLimiter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewAnalyzerTests.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewServiceTests.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewWorkerTests.cs`

**Interfaces:**
- `ISparkyTraceReviewAnalyzer.AnalyzeGroupAsync(SparkyReviewAnalyzerInput input, CancellationToken cancellationToken)` returns a validated diagnosis and zero or more typed candidate proposals; Phase 1 leaves proposals empty and delivers diagnosis only.
- `SparkyTraceReviewService.PreviewAsync`, `StartAsync`, `GetRunAsync`, `CancelAsync`, `ResumeAsync`, `SetTraceStatusAsync`, and `UpdateGroupMembershipAsync` are the sole orchestration entry points used by endpoints.
- `POST /admin/api/reviews` starts one persisted run from the previewed, operator-selected trace IDs; `GET /admin/api/reviews` and `GET /admin/api/reviews/{runId}` read run/group progress; `POST /admin/api/reviews/{runId}/cancel` and `/resume` control lifecycle.
- `PUT /admin/api/reviews/{runId}/groups/{groupId}/membership` persists explicit operator split/merge membership edits before candidate generation.
- `SparkyTraceReviewWorker` claims persisted runs sequentially and stores each completed group before starting the next.
- The review inference lease is background priority and cannot acquire the final configured interactive inference slot.

- [x] **Step 1: Write failing grouping tests.** Pin deterministic grouping for matching effective route/resolver/evidence signatures, isolation by profile/revision/bundle, user-controlled split/merge, and metadata-only groups.

- [x] **Step 2: Run focused service tests and confirm they fail.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~SparkyTraceReviewServiceTests`

Expected: FAIL because no review service/grouping implementation exists.

Persist operator-requested split/merge membership changes and re-run the affected diagnosis before candidate generation; model-proposed grouping must not silently replace deterministic groups.

- [x] **Step 3: Implement deterministic grouping and diagnosis inputs.** Build groups from recorded trace decisions first. Pass only bounded captured content, route/evidence metadata, and cited local bundle records to the analyzer; pass no player, account, character, Discord, or channel identifiers.

- [x] **Step 4: Add the local analyzer behind a fakeable interface.** Use the configured LM Studio endpoint and model, request strict JSON only, treat trace/evidence strings as untrusted data, reject unknown fields, and cap bytes, tokens, and duration. Do not persist model reasoning.

- [x] **Step 5: Add failing analyzer tests for prompt-injection text, invalid JSON, extra keys, oversized output, timeout, and local-model unavailability.** Candidate-count validation is deferred to Task 4, when model-generated typed proposals are introduced; Task 3's approved phase is diagnosis-only and the analyzer has no candidate output field.

- [x] **Step 6: Implement persisted background processing and recovery.** Register one review worker on the Admin Panel host; recover running jobs as `Interrupted`; resume only unfinished groups after profile/bundle revalidation; make group attempts idempotent; record safe failure codes without logging raw player content.

- [x] **Step 7: Protect live inference capacity and verify lease release.** Add a background acquisition path to `SparkyConcurrencyLimiter`; test that review cannot use the reserved interactive slot and releases its slot after completion or model exceptions.

- [x] **Step 8: Run focused analyzer/service/worker tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyTraceReviewAnalyzerTests|FullyQualifiedName~SparkyTraceReviewServiceTests|FullyQualifiedName~SparkyTraceReviewWorkerTests"`

Expected: PASS; worker restart and model failures preserve completed group data and never apply a profile change.

## Task 4: Add typed candidate schema, validation, and operator decisions

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewModels.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewValidator.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewAnalyzer.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewPersistence.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewPatchTests.cs`
- Modify: `src/Perpetuum.Tests/Unit/SparkyTraceReviewEndpointTests.cs`

**Interfaces:**
- `SparkyReviewPatch` is a discriminated typed union with exactly `RouteAlias`, `EntityAlias`, `RetrievalSettings`, and `AnswerGenerationSettings` variants.
- `SparkyTraceReviewValidator.TryValidatePatch(SparkyReviewPatch patch, SparkyProfileSnapshot target, out IReadOnlyList<string> errors)` rejects unsupported operations, duplicate aliases, ambiguous/missing canonical targets, unsupported languages/intents/categories, and out-of-range values.
- Review endpoints expose candidate list/detail, expectation edit/confirm, and accept/reject/defer with bounded operator reason.

- [x] **Step 1: Write failing validator tests for each allowed patch and each disallowed patch.** Include unknown JSON properties, duplicate route/entity aliases, canonical target absent/ambiguous in Dev bundle, bad locale/category/intent, `NaN`/infinite settings, and values outside the profile validator bounds.

- [x] **Step 2: Run focused patch tests and confirm failure.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~SparkyTraceReviewPatchTests`

Expected: FAIL because candidate patches have no typed schema or validator.

- [x] **Step 3: Implement strict patch records and the allowlist validator.** Reuse `SparkyProfileValidator` and `SparkyKnowledgeOverlayValidator` for equivalent bounds and canonical-target checks; never add a model-provided string to `PersonaStyle` or execute model output.

- [x] **Step 4: Enable zero-to-three proposal generation per group.** Validate and persist every proposal with source and target revision/bundle references, advisory confidence, evidence references, and suggested expectations; invalid output yields a diagnosis without candidates.

- [x] **Step 5: Add operator-edited expectation and decision endpoints.** Model-suggested expectations stay untrusted until reviewed; accepted/rejected/deferred records capture an optional reason and do not alter trace status automatically. Candidate editing is limited to the same typed patch allowlist and validator used for generated proposals.

- [x] **Step 6: Run patch, validator, endpoint, and existing overlay/profile tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyTraceReviewPatchTests|FullyQualifiedName~SparkyTraceReviewValidatorTests|FullyQualifiedName~SparkyTraceReviewEndpointTests|FullyQualifiedName~SparkyKnowledgeOverlayTests|FullyQualifiedName~SparkyProfileValidatorTests"`

Expected: PASS; only the four documented typed patch variants can be saved.

## Task 5: Replay candidates ephemerally and gate Dev-draft application

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyReplayService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyProfileManager.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceReviewPersistence.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyTraceReviewReplayTests.cs`
- Modify: `src/Perpetuum.Tests/Unit/SparkyReplayServiceTests.cs`
- Modify: `src/Perpetuum.Tests/Unit/SparkyProfileManagerTests.cs`

**Interfaces:**
- `SparkyReplayService.RunCandidateAsync(string targetBaseRevisionId, SparkyProfileDraft candidateConfiguration, IReadOnlyList<Guid> exampleIds, CancellationToken cancellationToken)` builds an ephemeral candidate snapshot and persists a review-linked replay without saving or activating a profile revision. The source profile/revision/bundle remain provenance on the review run and are not used as the candidate's runtime profile.
- `SparkyProfileManager.SaveReviewedDevCandidateAsync(string expectedBaseRevisionId, SparkyProfileDraft mergedConfiguration, string reason, CancellationToken cancellationToken)` performs a stale-base check, validates Dev, and saves through the existing immutable draft/audit path.

- [x] **Step 1: Add failing replay tests proving an ephemeral candidate does not change active/draft revisions.** Verify Active, target baseline, and candidate outputs use isolated contexts and identical recorded live-knowledge fixtures.

- [x] **Step 2: Add failing gate tests.** An unreviewed expectation cannot pass; affected-case failure or golden regression blocks automated merge; selected candidates that conflict on one field require explicit operator resolution; combined replay catches interactions that individual replays miss. Required/forbidden fact phrases shown only as reviewer checklists cannot auto-pass a case, and exact answer-string equality cannot fail one.

- [x] **Step 3: Extract shared replay execution without changing existing replay semantics.** Keep current `/admin/api/replays` behavior, storage, and result format compatible; add the ephemeral candidate path with candidate-run references in review storage.

- [x] **Step 4: Implement candidate patch application to a copied Dev configuration.** Start from the current Dev draft, or from the active Dev configuration when no draft exists; merge only explicitly selected candidates and reject a stale target revision/bundle. Conflicting edits remain blocked until the operator selects which candidate to keep or edits a typed value; persist that resolution and require replay again.

- [x] **Step 5: Implement affected-case and golden replay gate.** Automatically score only deterministic structured assertions supported by replay data (route, entity, sources, resolver outcome, and conversation-turn structure). Display required/forbidden facts as reviewed operator checklists unless represented by a reliable structured assertion; checklist-only expectations require an operator verdict and cannot produce an automatic pass. Never use answer string equality as a pass/fail criterion. Require explicit reviewed expectations for each affected trace.

- [x] **Step 6: Add combined replay and Dev draft save endpoint.** Save only when the current Dev base matches the analyzed base, schema validation passes, affected plus selected golden cases have no failed assertions, and every checklist-only case has an explicit operator pass verdict. Do not call activate or promote from this path.

- [x] **Step 7: Run focused candidate/replay/profile tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyTraceReviewReplayTests|FullyQualifiedName~SparkyReplayServiceTests|FullyQualifiedName~SparkyProfileManagerTests"`

Expected: PASS; successful application creates only a Dev draft and no regression can pass unnoticed.

## Task 6: Build the Trace Review Admin Panel workflow

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/styles.css`

**Interfaces:**
- The UI consumes only authenticated `/admin/api/reviews*`, `/admin/api/traces*`, and `/admin/api/evaluations*` endpoints from Tasks 2–5.
- Every run view shows source profile/revision/bundle and target Dev base revision/bundle; every model-generated field is labeled as a suggestion until reviewed.

- [x] **Step 1: Add semantic HTML for trace filters, preview, run list/detail, group membership, candidate diff, expectations, golden status, and cancellation/resume.** Use existing token dialog and panel layout; no separate listener or auth scheme.

- [x] **Step 2: Add plain-language helper text and distinct states.** Show `metadata only`, `needs expectations`, `needs code/data`, `stale`, `blocked`, `regression`, and `validated` as separate labeled outcomes.

- [x] **Step 3: Implement API calls and render with DOM text nodes.** Do not use `innerHTML` for trace/model text, patch rationale, provenance, or operator notes. Keep player content escaped through `textContent`. Provide controls to select/remove preview traces, split/merge group membership, edit allowlisted candidate values and expectations, record operator verdicts, and resolve candidate conflicts.

- [x] **Step 4: Add accessible progress, cancellation, resume, and failure behavior.** Disable invalid actions while requests are in flight; announce state changes via `aria-live`; on reconnect reload persisted run state rather than assuming volatile progress.

- [x] **Step 5: Verify JavaScript syntax; defer the manual browser walkthrough until the updated AI service is deployed.**

Run: `node --check src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`

Expected: exit code 0. The API lifecycle and persistence are covered by integration tests. The browser walkthrough at `https://127.0.0.1:5081/sparky-admin/` is an operator deployment check: filter/preview, start job, inspect group, edit expectations, run candidate replay, see golden regression, reject/defer, save a passing Dev draft, refresh page and verify persisted status, verify no Live control appears.

## Task 7: Add operator/deployment documentation and close acceptance gaps

**Files:**
- Modify: `docs/codebase/ARCHITECTURE.md`
- Modify: `docs/superpowers/sparky-tuning-workbench-operations.md`
- Modify: `src/Perpetuum.ItemStatsExporter/README.md`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceRetentionService.cs`
- Modify: focused Sparky review unit tests from Tasks 1–5 as required by review findings.

- [x] **Step 1: Add operator procedures.** Document profile/time/status filters, content-availability meaning, status vs feedback labels vs evaluations, grouping, model-suggested expectations, golden-case promotion/versioning, candidate variants, replay gates, interruption/resume, stale base, Dev draft, activation, Live promotion, and rollback.

- [x] **Step 2: Verify retention behavior with a test.** Content-retention cleanup must clear trace/evaluation/replay text using existing policy while preserving review status and non-content review metadata; metadata-retention cleanup must remove review rows according to linked trace retention.

- [x] **Step 3: Document the AI-only deployment boundary.** State that both published AI service and CLI companion are updated together; no Main/Live game-server binary or restart is needed.

- [x] **Step 4: Run the required unit tier and project build; record unrelated failures.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64`

Expected: pass; if unrelated failures occur, reproduce and report them without expanding this feature’s scope.

Run: `dotnet build src/Perpetuum.ItemStatsExporter/Perpetuum.ItemStatsExporter.csproj -c Release -p:Platform=x64 --no-restore`

Expected: successful build; report any pre-existing restore/network warnings separately.

- [x] **Step 5: Review runtime and security acceptance criteria.** Confirm in tests/code review that the Admin API stays on the existing loopback HTTPS listener, player answering continues if review storage is unavailable, the local model is the only analysis endpoint, Live revisions are untouched, and model text is never rendered as HTML or executable configuration. The deployment-specific browser walkthrough remains an operator step.

## Graph checks before implementation

`docs/graph/GRAPH_REPORT.md` lists `SparkyTraceStore` as a high-connectivity node. At planning time, a repository search found no `graph.json`, so the graph query data appears absent and CLAUDE.md permits skipping queries in that case. Before editing any of these existing types, check again and, if graph data is available, run:

```powershell
.\tools\query-graph.ps1 SparkyTraceStore -Direction in
.\tools\query-graph.ps1 SparkyAdminEndpoints -Direction in
.\tools\query-graph.ps1 SparkyReplayService -Direction in
.\tools\query-graph.ps1 SparkyProfileManager -Direction in
.\tools\query-graph.ps1 SparkyConcurrencyLimiter -Direction in
```

If graph data remains absent, proceed using the dependency review in the tasks and preserve existing constructor/API compatibility.

## Completion checklist

- [x] All 17 spec acceptance criteria map to an implementation task and focused test/manual check; deployment-specific manual UI check is called out above.
- [x] Focused workbench/profile/retention tests pass (61/61). The full suite has four failures in unrelated comparison/conversation tests (583 passed, 1 skipped), recorded in the SDD progress ledger.
- [x] New SQLite schema is additive and supports databases created before this feature.
- [x] No generated knowledge bundles or unrelated worktree files were modified.
- [x] No game server, Main, VDM, Live DB, or Discord update is part of implementation.
- [x] No commit is created.

## Code review follow-up

- Enforced loopback-only LM Studio endpoints for trace analysis before any captured trace content is sent.
- Preserved per-group source revision/bundle provenance for runs containing mixed source versions; manual grouping cannot merge incompatible versions.
- Allowed diagnosis-only review runs without a Dev target while keeping proposal generation unavailable until a Dev target exists.
- Marked unresolved and accepted-but-unapplied candidates stale when their captured Dev target changes; rejected, deferred, and already-applied decisions remain immutable audit outcomes. Terminal decisions cannot be overwritten by retries.
- Corrected preview totals so aggregate counts cover all matching traces, not only the displayed page.
- Excluded already-applied candidates from the apply picker and cleared unavailable selections to prevent known-failing repeat apply actions.
- Added regression coverage for these cases. Focused workbench/profile/retention tests pass 61/61; Release service build is clean. Full suite: 583 passed, 1 skipped, four known unrelated comparison/conversation failures.
- The local browser walkthrough remains an operator deployment check. No deployment or commit was performed.
