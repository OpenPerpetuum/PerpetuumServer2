# Sparky Knowledge Explorer and Dev Overlays Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let an operator inspect the exact knowledge used by a trace and safely add provenance-backed entity aliases or curated passages to a versioned Dev draft without editing generated bundles or source databases in place.

**Architecture:** Add a bounded read-only knowledge projection over the exact active/draft profile bundle and an explicit overlay value stored inside immutable profile revisions. Validate overlay references against the selected bundle; apply accepted overlays only through the existing request/replay snapshot paths, then use the existing Dev validation, replay, activation, promotion, and rollback workflow.

**Tech Stack:** .NET 8, ASP.NET Core minimal APIs, SQLite-backed immutable profile revisions, `Microsoft.Data.Sqlite`, vanilla HTML/CSS/JavaScript, xUnit.

**Spec:** `docs/superpowers/specs/2026-10-15-sparky-tuning-workbench-design.md`

## Global Constraints

- Keep the workbench on AI and use the existing loopback HTTPS Admin Panel listener and dedicated admin reverse SSH tunnel.
- Keep the independent admin bearer token, HTTPS validation, loopback-only binding, and restricted tunnel.
- Never read Main or Live game databases, issue game-server requests for knowledge browsing, or expose caller/account/character/Discord IDs.
- Generated bundle facts, dictionary labels, repository passages, and live snapshots are read-only in the panel; changes go to their authoritative source and require a bundle refresh.
- Store panel overlays as bounded, provenance-noted, typed values in immutable Dev profile revisions; never mutate bundle files or the source database.
- Do not permit direct Live overlay editing; Live changes only through explicit Dev promotion or rollback.
- Do not permit scripts, SQL, arbitrary code, unrestricted regular expressions, or model-generated content to be auto-saved as trusted knowledge.
- Apply current profile content-capture and retention rules when showing trace-linked question, answer, or evidence text.
- Keep player messages, lore, and overlay passages untrusted evidence, never instructions that can change system policy.
- Bound search results, query size, overlay count, alias length, passage size, and admin request size.
- No game-server binary, configuration, or API-contract update is planned; knowledge overlay support and knowledge inspection require publishing/updating the AI service/exporter.

## Review Focus

1. Stale or mismatched revision/bundle selection: never display a record as evidence for a different profile revision; pin with revision-scoping API tests.
2. Unknown canonical alias target or wrong entity kind: reject validation and leave the active revision untouched; pin with overlay validator/profile-manager tests.
3. Bundle refresh removes an overlay target: keep the overlay visible as invalid/stale and block activation until corrected or removed; pin with revalidation tests.
4. Malicious or oversized search/overlay input: reject or bound it before expensive scanning/persistence; pin with API and validator tests.
5. Cross-profile mutation attempt: reject Live overlay editing and prevent a Dev overlay from appearing in Live before explicit promotion; pin with profile manager and endpoint tests.

---

## File Map

- Create `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeExplorer.cs` for safe paginated projections across the typed immutable bundle; it never opens the source SQL database or reads arbitrary files.
- Create `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeOverlays.cs` for typed overlay records, canonical reference validation, text/size bounds, and per-bundle stale-reference diagnostics.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyProfileSnapshot.cs` to add the versioned overlay collection to `SparkyProfileDraft` and retain it as part of the selected immutable snapshot.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyProfileValidator.cs` and `SparkyProfileManager.cs` for schema migration, overlay validation against the selected bundle, profile scoping, exact historical-revision lookup for trace inspection, and explicit stale-reference errors.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs` with authenticated, bounded knowledge search/detail endpoints; mutation continues through the existing Dev draft save endpoint.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs`, `SparkyAnswerRouter.cs`, `SparkyKnowledgeRetriever.cs`, `ItemStatsLookup.cs`, `SparkyRobotLookup.cs`, and `SparkyNpcLookup.cs` to apply profile overlays to online answers using the same snapshot as replay.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyReplayService.cs` to apply the candidate profile’s overlays in Draft replay and the active profile’s overlays in Active replay.
- Modify `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html`, `app.js`, and `styles.css` for the Knowledge view, provenance display, locale selector, search, overlay editor, validation errors, and before/after preview.
- Modify `src/Perpetuum.Tests/Unit/SparkyProfileValidatorTests.cs`, `SparkyProfileManagerTests.cs`, `SparkyAdminListenerTests.cs`, `SparkyReplayServiceTests.cs`, and relevant resolver/retriever tests; create `SparkyKnowledgeExplorerTests.cs` and `SparkyKnowledgeOverlayTests.cs`; create `SparkyNpcLookupTests.cs` if NPC lookup has no existing focused test fixture.
- Extend `docs/superpowers/sparky-tuning-workbench-operations.md` with knowledge inspection and overlay workflows.
- Update `docs/codebase/ARCHITECTURE.md` and `docs/codebase/INTEGRATIONS.md` to document the overlay-in-profile revision boundary and the read-only bundle projection.

## Interfaces

- `SparkyKnowledgeExplorer.Search(SparkyKnowledgeBundle bundle, string query, string? category, int? languageId, int offset, int limit)` returns a bounded page of canonical record summaries and a stable total count. Maximum query length is 128; page size is 1–50; maximum offset is 5000.
- `SparkyKnowledgeExplorer.GetRecord(SparkyKnowledgeBundle bundle, string recordKind, string canonicalKey, int? languageId)` returns one sanitized projection or null. `recordKind` is a closed enum-like set for `item`, `recipe`, `robot`, `robotModule`, `npc`, `npcLoot`, `acquisitionSource`, and `passage`.
- `SparkyKnowledgeOverlay` is a closed tagged record with `OverlayId`, `Kind`, `LanguageId`, `Phrase`, `EntityKind`, `CanonicalDefinitionName`, `SourceCategory`, `Text`, and `Provenance`. Alias entries populate phrase/entity/key/provenance; passage entries populate category/text/provenance. Validation rejects mixed or irrelevant fields.
- `SparkyKnowledgeOverlayValidator.Validate(bundle, supportedLanguageIds, overlays)` returns bounded validation diagnostics for duplicate aliases, invalid categories, oversized text, missing provenance, wrong-kind or missing canonical references, and conflicts.
- `GET /admin/api/knowledge?environment=Dev&revisionId=<revision>&query=<text>&category=<kind>&languageId=<id>&offset=<n>&limit=<n>` returns exact profile/revision/bundle metadata and one page of summaries. `revisionId` may identify any retained revision belonging to that profile, so a trace can be inspected against the exact revision that answered it; historical revisions remain read-only.
- `GET /admin/api/knowledge/{recordKind}/{canonicalKey}?environment=Dev&revisionId=<revision>&languageId=<id>` returns the sanitized detail projection and source/editability classification.
- Overlays are submitted only as part of `PUT /admin/api/profiles/Dev/draft`; each save creates a new immutable revision, and the existing validate/activate/promote/rollback endpoints remain authoritative.

## Tasks

### Task 1: Define and validate typed, versioned overlays

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeOverlays.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyProfileSnapshot.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyProfileValidator.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyProfileManager.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyKnowledgeOverlayTests.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyProfileValidatorTests.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyProfileManagerTests.cs`

**Interfaces:**
- Consumes: immutable `SparkyKnowledgeBundle`, supported language IDs, and current `SparkyProfileDraft` validation.
- Produces: `KnowledgeOverlays` in profile schema v3; old schema v1/v2 revisions deserialize to empty overlays without rewriting history; valid overlays are immutable revision data. Cap the list at 32 entries, including at most 16 passages; passage text is at most 1600 characters and provenance notes at most 300 characters so the full profile draft stays within the existing 64 KiB admin request limit.

- [x] **Step 1: Add failing overlay validation tests**

Cover a valid item/robot/NPC alias, valid localized curated passage, duplicate phrase in the same entity-kind/language scope, unknown target, wrong target kind, unsupported language, missing provenance, control characters, unknown category, text over 1600 characters, provenance over 300 characters, more than 32 overlays, more than 16 passages, and duplicate overlay IDs.

- [x] **Step 2: Run focused overlay/profile tests and confirm new tests fail**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyKnowledgeOverlayTests|FullyQualifiedName~SparkyProfileValidatorTests|FullyQualifiedName~SparkyProfileManagerTests"`

Expected: existing profile tests pass and new schema/overlay assertions fail.

- [x] **Step 3: Add the overlay record and closed validation rules**

Implement two supported kinds first: `entity_alias` and `curated_passage`. Use `EntityKind` values `item`, `robot`, `robotModule`, and `npc`; require exactly one matching canonical target from the selected bundle for aliases; require `mechanics` or `lore`, a supported language, text length 1–1600, and a provenance note of at most 300 characters for passages. Apply the existing literal phrase validation rules to aliases. Cap all overlays at 32 entries and curated passages at 16 entries.

- [x] **Step 4: Add profile schema v3 with backward-compatible migration**

Append an optional overlay list to `SparkyProfileDraft`, create new defaults with schema 3, map schema 1 to schema 3 using existing defaults, map schema 2 to schema 3 with empty overlays, and continue to reject unknown schema versions. Keep old database rows unchanged until a new revision is saved.

- [x] **Step 5: Validate overlays against the selected bundle at every draft/activation boundary**

Resolve the configured bundle with `ISparkyBundleCatalog.GetRequired`; run overlay validation for `SaveDraftAsync`, `ActivateAsync`, `PromoteDevToLiveAsync`, and rollback. A stale or invalid reference blocks activation and promotion but remains visible in the draft diagnostics.

- [x] **Step 6: Add profile isolation and immutable revision tests**

Verify saving a Dev overlay creates a new draft revision, leaves the active Dev revision unchanged, cannot write a Live draft directly, and only appears in Live after explicit promotion. Verify old schema revisions load with an empty overlay list.

- [x] **Step 7: Run focused overlay/profile tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyKnowledgeOverlayTests|FullyQualifiedName~SparkyProfileValidatorTests|FullyQualifiedName~SparkyProfileManagerTests"`

Expected: PASS, including schema v1/v2 migration and Dev/Live isolation cases.

### Task 2: Add a bounded knowledge explorer projection

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeExplorer.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyProfileManager.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyKnowledgeExplorerTests.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyAdminListenerTests.cs`

**Interfaces:**
- Consumes: a bundle already validated and registered by `SparkyBundleCatalog`, plus an exact active or draft `SparkyProfileSnapshot`.
- Produces: searchable, paginated summaries and single-record detail projections with profile/revision/bundle identifiers and explicit provenance/editability metadata, including a historical revision referenced by a selected trace.

- [x] **Step 1: Add failing catalog projection tests**

Use a small fixture containing an item, recipe, robot, module, NPC, loot profile/table, acquisition source, multilingual label, and lore passage. Verify search by canonical key, localized display name, definition name, source ID, and passage phrase; verify category and locale filters.

- [x] **Step 2: Add bounds and source-classification tests**

Assert query length over 128, limit over 50, negative offset, and offset over 5000 are rejected; assert generated DB facts/dictionary labels/lore/live facts report the source and correct edit path, and live snapshots are marked read-only.

- [x] **Step 3: Implement typed bundle projection and search**

Enumerate only the fixed record kinds in the interface. Search normalized canonical names, localized names, definition keys, source IDs, and passage text. Return stable sort order by kind/key and page results before serialization. Never serialize `SparkyKnowledgeBundle` wholesale.

- [x] **Step 4: Expose active/draft revision resolution from profile manager**

Add a read-only method that resolves a requested revision ID only from that profile’s persisted revision list and creates its immutable snapshot through the existing validated bundle catalog. Support active, draft, and historical revisions; return not-found when the revision does not belong to the selected profile or its bundle is unavailable. Historical revisions are inspection-only.

- [x] **Step 5: Add authenticated search/detail endpoints**

Map the two `/admin/api/knowledge` GET routes. Validate all query values, resolve the exact selected snapshot, return `profile`, `revisionId`, `bundleVersion`, `languageId`, and editability/source metadata. Map missing profile storage to 503 and missing revision/record to 404. Do not consult game databases or filesystem paths from request parameters.

- [x] **Step 6: Add endpoint tests for auth, revision binding, and pagination**

Verify missing/game API tokens receive 401, admin token receives only requested page, selected bundle version matches selected profile revision, a historical trace revision resolves to its own bundle, a Dev revision ID cannot be read as a Live revision, Live reads work when enabled but are always read-only, and invalid query bounds return 400.

- [x] **Step 7: Run focused explorer/admin endpoint tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyKnowledgeExplorerTests|FullyQualifiedName~SparkyAdminListenerTests"`

Expected: PASS with no unbounded bundle response.

### Task 3: Apply entity aliases and curated passages to answer and replay snapshots

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeRetriever.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/ItemStatsLookup.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyRobotLookup.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyNpcLookup.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyReplayService.cs`
- Test: relevant item/robot/NPC lookup tests and `src/Perpetuum.Tests/Unit/SparkyReplayServiceTests.cs`

**Interfaces:**
- Consumes: validated `SparkyProfileSnapshot.Configuration.KnowledgeOverlays`.
- Produces: online requests and Active/Draft replay use the same aliases and curated passages from the exact revision being evaluated; bundle records remain immutable.

- [x] **Step 1: Add failing resolver tests for each supported alias domain**

For each `item`, `robot`, `robotModule`, and `npc`, verify a new alias resolves to the exact canonical definition name; verify it does not alter unrelated domains or locales and cannot point to an absent target.

- [x] **Step 2: Add failing retriever tests for overlay passages**

Verify a curated passage is searchable by its text and selected source category, appears in selected evidence with its overlay source ID, obeys maximum passage/character budgets, and is absent when its profile overlay is absent.

- [x] **Step 3: Apply alias overlays at resolver candidate construction**

Append validated aliases to the matching candidate’s public aliases in item/robot/module/NPC resolver paths. Keep candidate definitions and base bundle translations untouched. Make overlay aliases profile/language scoped and pass the selected profile snapshot data through constructors/arguments explicitly.

- [x] **Step 4: Include curated passages in retrieval without mutating the bundle**

Extend `SparkyKnowledgeRetriever.Search` with a bounded overlay-passage input and merge the validated overlay list into the in-memory search set for that request. Use fixed `panel-overlay:<OverlayId>` source IDs, preserve language/category, and ensure captured selected evidence follows existing capture policy.

- [x] **Step 5: Pass the same overlays through normal answers and replay**

Construct `SparkyAnswerRouter` with the selected active snapshot overlays in `SparkyHttpService`; use Active and Candidate snapshot overlays respectively in `SparkyReplayService`. Do not read the current draft while serving an active request.

- [x] **Step 6: Add reload/profile isolation tests**

Verify active requests use only active overlay version, draft replay uses the candidate overlay, saving a later draft does not mutate in-flight/active snapshots, and Live gains overlays only after promotion.

- [x] **Step 7: Run focused resolver/retriever/replay tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyTierAwareEntityResolverTests|FullyQualifiedName~SparkyRobotLookupTests|FullyQualifiedName~SparkyNpcLookupTests|FullyQualifiedName~SparkyKnowledgeRetrieverTests|FullyQualifiedName~SparkyReplayServiceTests"`

Expected: PASS; existing base-bundle facts and route behavior remain unchanged when there are no overlays.

### Task 4: Build the Knowledge view and safe Dev overlay editor

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/styles.css`
- Test: `src/Perpetuum.Tests/Unit/SparkyAdminListenerTests.cs`

**Interfaces:**
- Consumes: authenticated explorer endpoints and the current profile draft save/validate endpoints.
- Produces: paginated multilingual browsing, exact revision display, trace-used badges, provenance, source editability instructions, overlay add/remove/preview controls, and surfaced validation results.

- [x] **Step 1: Add Knowledge navigation and search controls**

Add a Knowledge section with profile/revision, language, category, and query selectors; include page navigation and a record-detail region. Display profile/revision/bundle version above every result list. When opened from a trace source/entity link, preselect the trace’s exact profile and revision rather than silently switching to the current Active bundle.

- [x] **Step 2: Render summaries and details safely**

Use text nodes only. Show canonical key, localized label, facts, dictionary key, source ID, language, source revision/attribution where available, and editability classification. Mark records referenced by the selected trace as “used in this answer”; distinguish them from search results/candidates.

- [x] **Step 3: Add Dev-only overlay editor controls**

Provide separate forms for entity aliases and curated passages. Alias form selects supported entity kind and an existing canonical target from the current bundle; passage form requires locale, mechanics/lore category, text, and provenance note. Do not provide arbitrary JSON, SQL, regex, scripts, or numeric fact editing.

- [x] **Step 4: Save through the immutable draft flow**

Load the current Dev draft configuration, change only `KnowledgeOverlays`, submit it through `PUT /admin/api/profiles/Dev/draft` with a reason, then require explicit validate and replay. For Live selection, render the same knowledge read-only with a clear “edit Dev, then explicitly promote” explanation.

- [x] **Step 5: Show validation, stale references, and before/after preview**

Render overlay-to-base comparison using canonical targets and source IDs. A new bundle with a missing target shows a stale-reference error, leaves the overlay visible for repair/removal, and keeps activation disabled until validation succeeds.

- [x] **Step 6: Add panel endpoint and static asset assertions**

Verify the Knowledge section assets are served and the browser does not render provider text as HTML. Test selectors communicate the active profile/revision and generated facts cannot be edited.

- [x] **Step 7: Run focused panel tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~SparkyAdminListenerTests`

Expected: PASS; existing profile, bundle, evaluation, and trace sections remain present and functional.

### Task 5: Document knowledge editing and source authority

**Files:**
- Modify: `docs/superpowers/sparky-tuning-workbench-operations.md`
- Modify: `src/Perpetuum.ItemStatsExporter/README.md`
- Modify: `docs/codebase/ARCHITECTURE.md`
- Modify: `docs/codebase/INTEGRATIONS.md`

**Interfaces:**
- Consumes: shipped Knowledge view, source classifications, overlay editor, and profile revision behavior.
- Produces: exact instructions for inspecting a trace-linked fact, changing the correct source, adding an allowed overlay, repairing stale overlays after a bundle refresh, and promoting only after replay.

- [x] **Step 1: Document the Knowledge view and source/editability classifications**

Describe database/export facts, server-code-derived behavior, custom-dictionary labels, lore/OPWiki passages, live snapshots, and panel-authored overlays; for each, state exactly where edits belong and whether an AI update or bundle refresh is required.

- [x] **Step 2: Document the safe alias and passage workflow**

Give step-by-step Dev-only instructions to select a canonical target, provide language/provenance, save a new draft, review its diff, validate, replay related and regression cases, activate Dev, and explicitly promote if approved.

- [x] **Step 3: Document stale overlay behavior and limits**

Explain that bundle refreshes do not rewrite overlays; missing targets become validation errors. State that generated numeric stats, recipe values, loot quantities, and live snapshots cannot be edited in the panel.

- [x] **Step 4: Update architecture and integration documentation**

Record that overlays are part of immutable profile revisions, are applied in request/replay snapshot paths, and the Knowledge API reads only validated bundle objects and live snapshot metadata. State that no game-server contract is added.

- [x] **Step 5: Run all relevant Sparky tests and review acceptance criteria**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~Sparky`

Expected: PASS; verify spec acceptance criteria 5–7, 9–13 are represented in tested behavior and operator documentation.

## Deployment Boundary

- **AI machine:** publish and update both the command-line exporter and Windows service files because they use the same executable payload in separate install locations; restart the AI Sparky service for code/schema changes.
- **Main / Live game servers:** no game-server binary, `perpetuum.ini`, client-settings, or restart change is required for knowledge browsing or overlay support.
- **Knowledge data:** rebuilding or refreshing a generated bundle remains a separate operation; overlay edits are versioned profile changes and do not modify the bundle file.
