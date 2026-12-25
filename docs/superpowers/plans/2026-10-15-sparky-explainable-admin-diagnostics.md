# Sparky Explainable Admin Diagnostics Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let an operator understand why Sparky selected a route, what resolver and evidence it reached, and whether a failure was routing, data, model, or delivery related, without exporting a trace.

**Architecture:** Add bounded, typed decision diagnostics to the existing trace pipeline and derive a stable human-readable decision path from persisted trace events. Render the path and a searchable glossary in the existing vanilla Admin Panel; reuse the current feedback, evaluation, replay, profile, and authentication flows.

**Tech Stack:** .NET 8, ASP.NET Core minimal APIs, SQLite through `Microsoft.Data.Sqlite`, vanilla HTML/CSS/JavaScript, xUnit.

**Spec:** `docs/superpowers/specs/2026-10-15-sparky-tuning-workbench-design.md`

## Global Constraints

- Keep the workbench on AI and use the existing loopback HTTPS Admin Panel listener and dedicated admin reverse SSH tunnel.
- Keep the independent admin bearer token, HTTPS validation, loopback-only binding, and restricted tunnel.
- Apply current content-capture and retention settings; never show or store uncaptured or expired question, answer, context, entity, or evidence text.
- Explain observable pipeline results only; never expose hidden model reasoning.
- Keep player/account/character IDs, Discord user IDs, credentials, and hidden model reasoning out of diagnostics and correction records.
- Keep diagnosis and replay read-only with respect to game databases and game-server requests.
- Keep Dev and Live isolated; Live changes only through explicit promotion or rollback.
- Bound all diagnostic strings, lists, trace exports, and admin requests; do not accept scripts, SQL, arbitrary code, or unrestricted regular expressions.
- No game-server binary, configuration, or API-contract update is planned; changes to AI trace instrumentation require publishing and updating the AI service/exporter.

## Review Focus

1. Content capture disabled or expired: the path must retain useful bounded reason codes while omitting all question-derived text and selected evidence; pin this in trace-store retention tests.
2. Route alias applied versus no alias applied: the path must distinguish the selected configured alias from the interpreter result without recording hidden reasoning; pin this in interpreter and trace tests.
3. Structured lookup not found versus unsupported operation: the diagnosis must not claim missing data when the trace identifies an unsupported group operation; pin the code-gap diagnostic in router/diagnosis tests.
4. Model unavailable or timed out after successful retrieval: the path must identify the model stage as the failure and preserve the earlier selected evidence; pin this in decision-path tests.
5. Delivery failure after an answered AI result: the path must show the answer-generation and delivery stages separately and attribute failure to delivery; pin this in timeline tests.

---

## File Map

- Modify `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs` to report which observable route rule selected the final interpretation, including alias match metadata and deterministic scope-policy changes.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs` to return typed resolver diagnostics: operation, entity kind, outcome code, canonical references/candidates when permitted, and capability-gap code when known.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs` to attach interpretation and resolver diagnostics to the existing `interpretation`, `retrieval`, and `answer` trace events.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs` to define bounded diagnostic records and the operator-facing decision-path response model.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyTraceEventValidator.cs` to validate diagnostic codes, enum-like values, list sizes, and text bounds.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyTraceStore.cs` with additive nullable SQLite columns, event read/write mapping, and content-capture/retention clearing for any diagnostic fields containing entity or evidence text.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyDiagnosticExporter.cs` so the opt-in content export contains the same diagnostics and remains content-free by default.
- Create `src/Perpetuum.ItemStatsExporter/SparkyDecisionPathBuilder.cs` to translate the ordered timeline into stable stage nodes and plain-language diagnosis codes; it must not infer hidden model reasoning.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs` so trace detail returns the decision path with trace and feedback labels.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyReplayService.cs` and `SparkyTraceModels.cs` so replay returns the same parsed/effective route and resolver references as live traces.
- Modify `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html`, `app.js`, and `styles.css` to render an accessible path, stage explanations, source references, and the glossary.
- Modify `src/Perpetuum.Tests/Unit/SparkyTraceEventValidationTests.cs`, `SparkyTraceStoreTests.cs`, `SparkyAdminListenerTests.cs`, and `SparkyDiagnosticExporterTests.cs`; create `SparkyDecisionPathBuilderTests.cs` and `SparkyQuestionInterpreterDiagnosticsTests.cs`.
- Create `docs/superpowers/sparky-tuning-workbench-operations.md` with the diagnostics and choice-help sections; the knowledge-browser/overlay plan will extend this same guide.
- Update `docs/codebase/ARCHITECTURE.md` and `docs/codebase/INTEGRATIONS.md` only if implementation adds a new persistent diagnostic contract or endpoint beyond the current trace/admin design.

## Interfaces

- `SparkyRouteDecisionDiagnostics` is an optional metadata-safe trace value containing `DecisionSource`, `ReasonCode`, and optional configured `MatchedAliasPhrase`; it never contains the raw player question or model chain-of-thought.
- `SparkyResolverDiagnostics` is an optional trace value containing bounded `Operation`, `EntityKind`, `OutcomeCode`, optional `CapabilityCode`, and canonical entity references/candidates. Entity-name fields are content and follow profile capture/retention rules.
- `SparkyDecisionPathNode` contains `Stage`, `Status`, `DecisionCode`, `SummaryCode`, `SelectedSourceIds`, and optional permitted display references. Localized operator copy is resolved from a fixed code catalog, not generated from a model.
- `SparkyDecisionPathBuilder.Build(SparkyTraceTimeline timeline, bool contentAvailable)` returns `SparkyDecisionPath`; if content is unavailable it uses only metadata-safe fields.
- `GET /admin/api/traces/{requestId}?environment=Dev|Live` returns the existing `trace` and `labels` plus `decisionPath`; the existing admin auth and `Cache-Control: no-store` middleware still applies.

## Tasks

### Task 1: Add bounded decision diagnostics to trace storage

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceEventValidator.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceStore.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyTraceEventValidationTests.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyTraceStoreTests.cs`

**Interfaces:**
- Consumes: current `SparkyTraceEvent`, profile capture flag, additive `EnsureColumn` migration pattern in `SparkyTraceStore`.
- Produces: nullable `RouteDecision` and `ResolverDiagnostics` properties that survive a store round-trip when captured and are scrubbed correctly when not captured.

- [x] **Step 1: Add failing validator tests for bounded diagnostics**

Add tests that accept a valid route decision and resolver diagnostic, reject unknown decision/outcome codes, reject an alias phrase over 80 characters, reject more than eight entity references, and reject canonical names over 128 characters.

- [x] **Step 2: Run the focused validator tests and confirm the new cases fail**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~SparkyTraceEventValidationTests`

Expected: existing tests pass and each new diagnostic validation case fails until the new members and validators exist.

- [x] **Step 3: Add trace records and validation rules**

Add the two typed diagnostic records and optional event properties. Use a closed allowlist for `DecisionSource`, reason/outcome codes, and `EntityKind`; validate lengths and counts before serialization. Do not add raw question or model-generated explanation text to these metadata records.

- [x] **Step 4: Add additive SQLite persistence and capture scrubbing**

Add nullable JSON columns with `EnsureColumn`, bind/read the diagnostics with the event, and include them in metadata hashing. When `captureContent` is false, retain route reason codes but clear alias/entity display values and resolver candidates. Extend content-retention cleanup to clear the same content-bearing fields.

- [x] **Step 5: Add store tests for round-trip, capture-off, and expiry behavior**

Verify captured diagnostics round-trip; with capture disabled, reason codes remain but text-bearing references are null; after content retention, the same text is cleared while metadata remains; after metadata retention, the trace is deleted.

- [x] **Step 6: Run the focused trace tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyTraceEventValidationTests|FullyQualifiedName~SparkyTraceStoreTests"`

Expected: PASS, including old rows created before the additive columns existed.

### Task 2: Instrument route choice and resolver outcomes

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyQuestionInterpreterDiagnosticsTests.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyAnswerRouterDiagnosticsTests.cs`

**Interfaces:**
- Consumes: Task 1 `SparkyRouteDecisionDiagnostics` and `SparkyResolverDiagnostics`.
- Produces: route metadata identifying model/fallback/route-alias/context-follow-up selection, and resolver metadata identifying structured lookup outcome without adding arbitrary explanation text.

- [x] **Step 1: Add failing tests for route-source diagnostics**

Cover a model route with no alias, a matching literal alias, a language-mismatched alias, and an excluded phrase. Assert the selected intent remains unchanged from current behavior and diagnostics report only the actual applied rule.

- [x] **Step 2: Run the focused interpreter tests and confirm diagnostic assertions fail**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~SparkyQuestionInterpreterDiagnosticsTests`

Expected: routing behavior tests pass; new diagnostic assertions fail until the route metadata is returned.

- [x] **Step 3: Return route metadata from interpretation**

Extend `SparkyQuestionInterpretation` with a typed route-decision value. Capture the selected alias phrase only from the configured alias object. Mark deterministic fallback and context-follow-up selections with fixed codes; do not copy or summarize the model's private reasoning.

- [x] **Step 4: Add failing tests for resolver diagnosis classes**

Cover successful structured lookup, exact entity not found, known unsupported item-family aggregation in NPC loot ranking, missing evidence, model timeout after retrieval, and successful answer followed by failed delivery events. Assert the stages are distinguished rather than collapsed into a single failure label.

- [x] **Step 5: Add resolver diagnostic codes at the source of each known result**

Populate `SparkyResolverDiagnostics` alongside `SparkyAnswerResult` at the relevant structured resolver branches. Use a dedicated capability code for recognized item-family ranking that is not implemented; retain ordinary `not_found` for an unknown single entity. Attach route metadata to the interpretation event and resolver metadata to retrieval/answer events in `SparkyHttpService`.

- [x] **Step 6: Run focused interpreter/router tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyQuestionInterpreterDiagnosticsTests|FullyQualifiedName~SparkyAnswerRouterDiagnosticsTests"`

Expected: PASS, with all existing answer status and selected-source behavior unchanged.

### Task 3: Build and serve a deterministic decision path

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyDecisionPathBuilder.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyDecisionPathBuilderTests.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyAdminListenerTests.cs`

**Interfaces:**
- Consumes: ordered `SparkyTraceTimeline` and optional typed diagnostics.
- Produces: `SparkyDecisionPath` with nodes ordered as ingress/queue, interpretation, retrieval/resolution, answer generation, and delivery; each node has a fixed display code and only source IDs that appeared in the trace.

- [x] **Step 1: Add failing pure-builder tests**

Create timelines for the five Review Focus cases. Assert stable node order, diagnosis codes, explicit not-run stages, and the distinct “recognized item-family ranking is unsupported” diagnosis for the documented NPC-kernel trace.

- [x] **Step 2: Run decision-path tests and confirm they fail before the builder exists**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~SparkyDecisionPathBuilderTests`

Expected: FAIL because the builder/model does not yet exist.

- [x] **Step 3: Implement `SparkyDecisionPathBuilder.Build` as a pure projection**

Map persisted stage/outcome and typed diagnostic codes to fixed stage labels and explanation codes. If no answer event exists, show that generation was not reached; if AI answered but delivery failed, show delivery as the failed node. Do not claim a cause that is absent from the trace.

- [x] **Step 4: Return the decision path in authenticated trace detail**

Extend the trace-detail response with `decisionPath` while preserving the current `trace` and `labels` shape. Use the stored capture policy to choose the content-safe path projection. Keep endpoint failures mapped to existing bounded API errors.

- [x] **Step 5: Add endpoint tests for authentication and response compatibility**

Verify no-token and game-token calls remain 401; the admin token receives the old trace and labels plus `decisionPath`; an uncaptured trace does not return question/answer/evidence text through the new projection.

- [x] **Step 6: Run focused builder and admin-listener tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyDecisionPathBuilderTests|FullyQualifiedName~SparkyAdminListenerTests"`

Expected: PASS, including the existing route-isolation and authorization tests.

### Task 4: Render the route/evidence path and explanations

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/styles.css`
- Test: `src/Perpetuum.Tests/Unit/SparkyAdminListenerTests.cs`

**Interfaces:**
- Consumes: trace-detail `decisionPath` response from Task 3.
- Produces: an accessible, ordered route visualization with visible summaries, expandable details, selected source references, and explicit failure stage.

- [x] **Step 1: Add static panel assertions for accessible decision path**

Extend the listener test to verify the panel ships the `Decision path` heading, ordered-list landmark, and glossary container.

- [x] **Step 2: Add the decision-path section to the trace detail markup**

Use a semantic `<ol>` with each node rendered as a list item; include a live-region message for absent, uncaptured, and expired diagnostics. Keep existing review and export controls intact.

- [x] **Step 3: Render decision nodes without HTML string injection**

In `app.js`, use `createElement`, `textContent`, and allowlisted status classes for each node. Show parsed route, selected effective route, route-rule source/reason, resolved canonical keys, selected evidence IDs, model status, and delivery outcome only when present in the response.

- [x] **Step 4: Add compact responsive visual styles**

Use CSS borders/markers to connect ordered nodes, state colors with text labels (not color alone), and preserve readable layout at a 320px viewport and keyboard focus visibility.

- [x] **Step 5: Verify static assets and existing panel smoke test**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~SparkyAdminListenerTests`

Expected: PASS; test asserts index and decision-path script/style resources are served from the existing loopback admin listener.

### Task 5: Explain every operator choice with a glossary

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/index.html`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/styles.css`
- Test: `src/Perpetuum.Tests/Unit/SparkyAdminListenerTests.cs`

**Interfaces:**
- Consumes: fixed definitions for current `SparkyConversationScope`, `SparkyIntent`, focus enums, resolver outcomes, feedback labels, and evaluation expectation properties.
- Produces: inline descriptions for each selectable/currently editable operator concept and a searchable in-panel glossary.

- [x] **Step 1: Add a glossary definition table and coverage assertion**

Define one entry per supported scope, intent, focus, resolver outcome, feedback label, evaluation expectation, profile option, and trace filter. Each entry must state “what this means,” “when to use it,” and one short example. Add a test that enumerates the C# enum names and fails when any operator-visible enum value has no glossary entry.

- [x] **Step 2: Replace ambiguous expectation text entry with typed choices where the domain is finite**

Use select controls for expected scope and intent, keep entity/source/fact expectations as text lists, and add a visible explanation beside each control. Preserve JSON/API field names and the existing evaluation request contract.

- [x] **Step 3: Add help affordances for existing profile and trace controls**

Add adjacent descriptions for route aliases, source categories, temperature/top-p, capture/retention, revision activation, replay expectations, feedback labels, trace source/status, and export content. Do not hide essential explanations in browser-only hover tooltips.

- [x] **Step 4: Implement glossary search and term links**

Provide a keyboard-accessible filter over the fixed glossary definitions. Link route-path terms and evaluation fields to their matching glossary entry using text-safe DOM APIs.

- [x] **Step 5: Run enum coverage and panel smoke tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyAdminListenerTests|FullyQualifiedName~SparkyTraceEventValidationTests"`

Expected: PASS; every operator-facing enum choice has a definition and existing evaluation submission still sends the existing schema.

### Task 6: Show route and resolver diagnostics in Active-versus-Draft replay

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyReplayService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/styles.css`
- Test: `src/Perpetuum.Tests/Unit/SparkyReplayServiceTests.cs`

**Interfaces:**
- Consumes: Task 2 resolver diagnostics and each Active/Candidate replay output.
- Produces: a side-by-side per-turn comparison containing scope, parsed/effective intent and focus, canonical entity references, selected source IDs, resolver outcome, answer, and model/revision/bundle metadata.

- [x] **Step 1: Add failing replay projection assertions**

Run a one-turn and multi-turn evaluation case through Active and Candidate. Assert each output retains its own route, canonical entity references, selected sources, resolver outcome, answer, and profile metadata; assert candidate diagnostics do not leak into Active output.

- [x] **Step 2: Extend replay output with resolver references**

Add a nullable typed resolver diagnostic field to `SparkyReplayOutput` and populate it from the same `SparkyAnswerResult` used for the answer. Keep existing JSON fields and older stored replay rows backward-compatible.

- [x] **Step 3: Render the two outputs as labeled comparison columns**

Update replay rendering to show Active and Draft in separate labeled columns for every turn. Show the route, entity, source IDs, outcome, answer, and revision/model/bundle metadata in the same order; use text nodes and clearly show missing fields instead of omitting the row.

- [x] **Step 4: Add responsive and accessible comparison styling**

Render side-by-side columns on wide screens and stack Active before Draft on narrow screens. Keep labels visible without relying on color and preserve keyboard navigation.

- [x] **Step 5: Run replay and panel tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyReplayServiceTests|FullyQualifiedName~SparkyAdminListenerTests"`

Expected: PASS; old stored replay JSON still loads and new replay results display both revisions' distinct diagnostics.

### Task 7: Carry available conversation context into evaluation creation

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminEndpoints.cs` only if the current trace-detail payload lacks a captured context field.
- Test: `src/Perpetuum.Tests/Unit/SparkyAdminListenerTests.cs`
- Test: `src/Perpetuum.Tests/Unit/SparkyTraceStoreTests.cs`

**Interfaces:**
- Consumes: captured `ContextTurns`, selected trace question, and existing `POST /admin/api/evaluations` request shape.
- Produces: a prefilled, editable turn sequence in chronological order; uncaptured or expired context produces a clear warning and still allows a one-turn case when the question is available.

- [x] **Step 1: Add a trace-to-evaluation prefill test for multi-turn traces**

Append a trace with two captured prior turns and the current question. Assert the evaluation editor sequence is ordered and the request keeps `RequestId`, expectation fields, and note unchanged.

- [x] **Step 2: Reuse trace detail data to populate the sequence editor**

On trace selection, map each stored user/assistant turn in chronological order and append the selected question as the final user turn only if it is not already present. Do not copy answer text into a player question turn.

- [x] **Step 3: Surface missing-content behavior**

If the selected trace lacks question/context because capture was disabled or content expired, show the exact reason and keep the existing one-turn manual entry behavior; do not synthesize missing turns.

- [x] **Step 4: Run evaluation/trace tests**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SparkyAdminListenerTests|FullyQualifiedName~SparkyTraceStoreTests"`

Expected: PASS, with captured context prefilled and no uncaptured data reconstructed.

### Task 8: Write the operator guide and verify coverage

**Files:**
- Create: `docs/superpowers/sparky-tuning-workbench-operations.md`
- Modify: `src/Perpetuum.ItemStatsExporter/README.md`
- Modify: `docs/codebase/ARCHITECTURE.md` and `docs/codebase/INTEGRATIONS.md` only if the implemented diagnostic event contract changes the documented system boundary.

**Interfaces:**
- Consumes: shipped decision path, glossary, trace-to-evaluation flow, existing Dev/Live workflow.
- Produces: actionable instructions for diagnosing a sample trace and saving a reviewed case, including what changes require AI update versus game-server update.

- [x] **Step 1: Document the exact trace-reading workflow**

Write steps for opening the AI or Main panel, selecting profile/time range/source, choosing a trace, reading each path stage, distinguishing missing data from unsupported operation/model/delivery failure, and opening related source IDs.

- [x] **Step 2: Document choice definitions and correction boundaries**

Explain scope/intent/focus/resolver outcome, feedback versus evaluation, content capture/retention, export-content checkbox, and the rule that route aliases do not add unsupported resolver operations.

- [x] **Step 3: Document save/replay/activate/promotion/rollback safety**

List Dev-only correction steps, replay criteria, explicit Live promotion, rollback, and how to preserve selected trace/context without including uncaptured content. Add a clearly marked future section: reviewed operator corrections may later be clustered by the local model into provenance-backed typed draft suggestions, but the current workbench does not auto-learn, auto-activate, fine-tune weights, or promote Live.

- [x] **Step 4: Link the guide from the existing exporter README**

Add a single direct link under the existing Admin Panel section rather than duplicating the runbook.

- [x] **Step 5: Self-review against spec acceptance criteria 1–4, 8–10, and 13**

Check the code, trace export, UI, and guide for consistent terminology; confirm the NPC common-kernel trace is identified as a known unsupported family-ranking operation only when the trace carries that diagnostic, and that automatic correction suggestions are documented as a later, operator-reviewed roadmap item rather than a current feature.

- [x] **Step 6: Run the complete relevant Sparky test set**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~Sparky`

Expected: PASS; any unrelated pre-existing failures are recorded with their test names and are not “fixed” by reverting existing workspace changes.

## Deployment Boundary

- **AI machine:** publish and update both the command-line exporter and the Windows service files because they are the same executable payload in two install locations; restart the AI Sparky service for code/schema changes.
- **Main / Live game servers:** no game-server binary, `perpetuum.ini`, client-settings, or restart change is required for this Admin Panel diagnostics work.
- **Profile configuration:** glossary/trace UI and existing profile changes remain hot-reloadable; diagnostic event changes require the AI service update above.
