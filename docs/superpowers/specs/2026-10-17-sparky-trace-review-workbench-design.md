# Sparky Trace Review Workbench Design

**Status:** Draft for review  
**Date:** 2026-10-17  
**Scope:** Operator-triggered diagnosis and code-free correction proposals from Sparky traces

## Context

The Sparky Admin Panel already supports trace browsing, diagnostic feedback labels, reviewed evaluation examples, Dev profile drafts, profile validation, and Active-versus-Draft replay. Operators currently have to inspect traces manually, decide what failed, create correction cases, adjust supported settings, and repeat replay themselves.

The tuning-workbench roadmap in `2026-10-15-sparky-tuning-workbench-design.md` describes future model-generated typed patch suggestions. This design turns that direction into an operator-triggered batch workflow. It does not add online training or allow a model to edit an active profile.

Current feedback labels (`wrong_route`, `missed_entity`, `retrieval_miss`, `incorrect_fact`, `language`, `style`, `context`, `delivery`, and `infrastructure`) describe failure categories. They do not indicate whether an operator has finished reviewing a trace. Evaluation-case existence also does not mean the trace is resolved. A separate review status is required.

## Goals

- Let an operator select a bounded set of traces by profile, time range, source, outcome, feedback label, and review status.
- Group similar traces and produce concise, evidence-linked diagnosis summaries.
- Suggest a small number of alternatives for fixes that can be expressed using already-supported, typed profile settings.
- Evaluate every candidate against affected reviewed cases and a protected golden regression set before acceptance.
- Let the operator accept or reject suggestions, record a reason, and merge accepted suggestions into a Dev draft.
- Keep the existing validation, activation, promotion, and rollback controls authoritative.
- Persist review jobs and their results so service restarts do not silently lose completed analysis.
- Make the workflow extensible to future correction types through bounded domain adapters.

## Non-goals

- Automatic activation of Dev or promotion to Live.
- Automatic editing of Live profile revisions.
- Model-weight fine-tuning, online learning, or automatic changes to the model itself.
- Arbitrary code, shell commands, SQL, scripts, unrestricted regular expressions, or generated executable rules.
- Inventing or modifying item, robot, NPC, season, or lore facts in the knowledge bundle.
- Automatic correction of a server capability gap or a source-data error.
- Scheduled review jobs in the first implementation. Scheduling may later create pending review work only.
- Reading a game database, calling a game server, or sending requests to game or Discord channels during diagnosis or replay.

## Design summary

The Workbench runs an explicit review job for one selected trace profile. It uses deterministic trace diagnostics first, then the local LM Studio model to summarize recurring patterns and propose only allowlisted typed changes. Model output is treated as untrusted data and validated against the current Dev bundle and profile schema.

Each trace has a review status independent of feedback labels and evaluation cases:

- `New`: not yet triaged; this is the implicit status for legacy traces with no status row.
- `InReview`: assigned to a persisted review run.
- `Resolved`: an operator has confirmed the issue is addressed or intentionally closed.
- `Deferred`: the operator is waiting for more evidence or a later capability/source update.

Statuses are changed only by the operator or by a review-run lifecycle transition. Diagnostic labels remain independent, allowing a trace to be `Resolved` and still labeled `wrong_route`. Starting a run moves selected `New` traces to `InReview`; completing, cancelling, or interrupting a run does not mark them `Resolved`. The operator resolves or defers them after reviewing the result. A trace may be re-opened to `New` by an explicit operator action.

## Operator workflow

### 1. Select and preview traces

Add a **Trace Review** view to the existing Admin Panel. The operator selects:

- Source profile (`Dev` or `Live`).
- Time range in UTC.
- Optional source, outcome, and diagnostic feedback labels.
- Review status (`New`, `InReview`, `Resolved`, `Deferred`, or any combination).
- A bounded maximum trace count, with a conservative configured default and a hard service limit.

Before starting, the panel shows the matching trace count, count with captured content still available, count with metadata only, and counts by diagnostic label/outcome. The operator can inspect and remove individual traces from the run. Content unavailable due to capture settings or retention is never reconstructed.

The review target is always a Dev draft. A run may analyze Live traces, but its results show the source profile/revision/bundle and the target Dev revision/bundle separately. A mismatch is visible. Candidates that refer to missing or incompatible Dev entities are blocked until the operator chooses a compatible target; Live remains unchanged.

### 2. Diagnose and group

First use recorded decision-path facts to classify observable outcomes, including:

- Trigger, queue, API, delivery, or infrastructure failure.
- Interpretation/scope/intent/focus selection.
- Alias or canonical entity resolution.
- Retrieval query and selected knowledge evidence.
- Resolver capability and outcome.
- Model answer status and profile/bundle/revision metadata.

Group traces using stable diagnostic signatures (for example, same effective intent, resolver outcome, and missing entity/evidence pattern). The local model may suggest that groups are semantically related, but the UI shows the trace membership and allows the operator to split or regroup before proposals are generated. Do not merge traces across incompatible profiles or bundle versions without showing that distinction.

For each group, show a short diagnosis with confidence, evidence links, relevant trace IDs, selected bundle records/source IDs, and an explicit category:

- `Supported profile correction`.
- `Needs operator expectation`.
- `Needs code capability`.
- `Needs source data or knowledge update`.
- `Insufficient trace evidence`.
- `Infrastructure or delivery issue`.

The explanation must be based on logged decisions and cited trace/bundle references. It must not expose hidden model reasoning or imply a model call occurred when the trace shows that it did not.

### 3. Propose candidate variants

For a group that may be corrected through a supported profile change, generate zero to three distinct candidates. Each candidate contains:

- Stable candidate ID and review-run/group references.
- A typed patch using the allowlisted schema.
- A short rationale and advisory confidence band (low/medium/high). Confidence is the model's estimate, not a calibrated probability and never a pass/approval signal.
- Supporting trace references and the exact source profile/revision/bundle versions.
- Target Dev revision/bundle versions.
- Expected evaluation assertions and their provenance, marked as model-suggested until reviewed.
- Validation status and any incompatibility or conflict.

Candidate lifecycle states are `Proposed`, `NeedsExpectations`, `Validating`, `Validated`, `Regression`, `Blocked`, `Accepted`, `Rejected`, `Deferred`, and `Stale`. A candidate becomes `Stale` when its target Dev base revision or bundle changes; it must be revalidated and replayed before it can be merged.

Initial patch types are limited to:

1. Add or adjust a literal route alias using an existing intent and supported language/priority/exclusion fields.
2. Add an entity alias pointing to exactly one existing canonical item, robot, robot module, or NPC in the target Dev bundle.
3. Change supported retrieval settings: passage count, character budget, minimum score, or allowed source categories.
4. Change supported numeric answer settings: temperature or top-p, within the existing profile validator bounds.

The initial automated proposal flow does not change arbitrary persona prompt text, model IDs, route code, knowledge facts, or knowledge overlays. A future schema may add bounded correction types after their semantics and validation are specified. A model may identify a source-data/knowledge issue and link the relevant evidence, but the operator changes that source through its existing workflow.

All patch payloads are strict typed JSON with size/count limits. Unknown fields, unsupported operations, invalid canonical references, invalid route intents/languages, or unsafe numeric values are rejected. The model cannot call tools or access the filesystem, database, shell, network, game server, or Discord.

### 4. Establish expectations and regression coverage

Candidate replay must evaluate behavior rather than compare answer strings alone. Each affected trace must have a reviewed evaluation case with explicit, bounded expectations. Reuse existing evaluation cases where available. Otherwise, the model may propose expectations from observable trace data, but an operator must review/edit them before they can be treated as pass criteria.

Add a `golden` designation to evaluation examples. Golden examples are a protected regression set:

- Candidate generation and automated review runs cannot create, edit, or remove golden examples.
- An operator explicitly promotes a reviewed evaluation example to golden through a separate action with an audit reason.
- Editing an existing golden example creates a new reviewed version; it does not silently rewrite prior replay expectations.
- Draft candidates are replayed against the affected cases and the selected golden set under the target Dev profile.
- When no meaningful assertion exists, the result is `Needs operator expectation`, not a pass.

The evaluator compares structured properties where possible (scope, intent, entities, source IDs, resolver outcome, required facts, forbidden claims, and conversation-turn behavior). Answer phrasing may vary. A model judge may be used only to prioritize human review in a later phase; it cannot independently declare a candidate correct or allow a regression.

### 5. Review, apply, and close

The panel presents each candidate with:

- A before/after typed diff.
- The diagnosis and observable decision path.
- Supporting traces, exact evidence/source references, and source/target version differences.
- The proposed expected assertions.
- Per-case and golden-set replay outcomes, including all regressions.
- Conflicts with other candidates or with the current Dev draft.

The operator can reject or defer a candidate with an optional reason, edit its supported typed values, or select it for application. Rejection/defer feedback is stored as review data, not used as ground-truth knowledge automatically.

Selected candidates are merged against the latest Dev draft using typed operations. A stale-base check rejects the merge if the Dev draft changed since analysis. Conflicting edits require operator resolution. The merged draft is replayed against the combined affected cases and golden set. The Workbench does not save a candidate set as an accepted Dev draft if it fails structural validation; evaluation regressions remain visible and require operator resolution before the draft can be saved through this workflow. An operator may still use the existing manual editor for an intentional exception, which remains subject to normal validation/replay and audit.

If Dev is disabled or has no valid target revision/bundle, the run may still produce diagnosis-only results, but it cannot generate applicable patch candidates or write a draft.

After saving the Dev draft, the existing operator workflow remains unchanged: validate, replay, activate Dev, test through Main as needed, then explicitly promote to Live. Trace statuses are not automatically marked resolved just because a candidate was accepted or saved; the operator resolves the group after confirming the intended outcome.

## Persistence and lifecycle

Persist review data in the existing local trace SQLite store with additive, forward-compatible migrations. Introduce separate records for:

- Per-trace review status and status-change audit history.
- Review runs, filter snapshot, selected trace IDs, counts, progress, timestamps, an admin-action marker, status, and safe failure code. The current shared admin-token model does not provide an individual operator identity, so the Workbench does not invent or collect one.
- Diagnosis groups and their source trace references.
- Candidate typed patch, version references, proposed assertions, candidate status, operator decision, and replay references.
- Golden evaluation designation/history.

Review states should include `Queued`, `Running`, `Interrupted`, `Completed`, `Cancelled`, and `Failed`. Persist progress/results as each group completes. After process restart, a running job becomes `Interrupted`; an operator may resume only unfinished groups after the service revalidates profile/bundle versions. Reprocessing a completed group must be idempotent or create an explicit new attempt. Cancellation never deletes completed results.

Review records reference existing trace/evaluation content rather than duplicating raw questions or answers. Existing content-retention rules continue to clear captured text and replay output. Metadata, status, patch shape, and audit history may remain until metadata retention. The UI must label expired/missing content and must not imply that a diagnosis can be reproduced from metadata alone.

## Resource controls

- One active automatic review run at a time in v1.
- Hard limits on selected traces, per-trace text size, group count, candidates per group, stored output bytes, model tokens, and total analysis time.
- Process groups sequentially and at lower priority than player-facing answer inference; reserve the existing service capacity for Live requests.
- Support progress inspection and cancellation from the panel.
- Run analysis only against the configured local LM Studio endpoint; no third-party service.
- Make the run profile and target Dev revision explicit at start and in every result.

Limit values are panel/service configuration and are not player-facing routing controls. Resource saturation should stop or pause the review cleanly with persisted progress rather than delay or disable Live answers.

## Security and privacy

- Continue using the existing loopback-only HTTPS Admin Panel listener, independent admin bearer token, and restricted reverse SSH tunnel.
- Review APIs are admin-only and are not exposed through the game API listener.
- Player messages, answers, notes, and retrieved passages are untrusted input and may contain prompt-injection text. Analysis prompts must tell the model to treat them only as evidence; no privileged tools are available to the model.
- Never send caller, account, character, Discord user, or channel IDs to the model or store them in candidate patches.
- Do not store hidden model reasoning. Persist only bounded diagnosis summaries, confidence bands, typed candidates, and provenance references.
- Enforce current content-capture, retention, and profile access controls. Runs with content-disabled traces receive metadata-only diagnosis or an explicit insufficient-evidence result.
- Sanitize and validate every generated patch server-side before it can be previewed or applied.

## Failure behavior

- No available content: report limited metadata-only analysis; do not generate answer/content corrections.
- Local model unavailable, times out, or produces invalid output: persist deterministic findings completed so far and mark the affected group as analysis unavailable/failed; do not apply any partial patch automatically.
- No supported patch: show code/data/source boundary with references and offer to create/reuse an evaluation case.
- Target Dev bundle or draft changed: mark candidate stale and require re-analysis or explicit rebase followed by validation and replay.
- Golden regression or affected-case failure: candidate is not eligible for one-click merge; show failing assertions and allow editing/retesting.
- Review database unavailable: disable job creation and status mutation; preserve ordinary Sparky answering behavior.
- Service stop: persist completed work; convert active group/run to `Interrupted` for operator resume.

## Deployment boundary

This is an AI-side Admin Panel and Sparky service feature. It requires publishing and updating the Sparky service and its command-line companion on the AI machine. It does not change the game-server request contract, require a Main/Live game-server binary update, access the Live database, or require a game-server restart. Updating Admin Panel static assets is part of the same AI publish.

## Phased implementation

1. **Review lifecycle and golden set:** additive storage/API support for trace status, status audit, evaluation golden designation, and bounded review-run records; basic panel selection, preview, and status UI.
2. **Diagnosis-only runs:** persisted bounded jobs, deterministic diagnosis/grouping, local-model summaries, evidence path display, and operator inspection. Do not generate patches in this phase.
3. **Typed candidate proposals:** allowlisted patch schema, candidate display/edit/reject, version pinning, target-case expectations, and validation.
4. **Automated replay and apply:** affected-case plus golden-set replay, candidate comparison, conflict detection, merge into Dev draft, and combined replay before save.
5. **Operational hardening:** interrupted-job resume, retention behavior, resource prioritization, operator guide, and bounded failure/recovery handling.
6. **Later:** scheduled review creating pending inbox items only; additional typed adapters; optional offline fine-tuning only after a stable, privacy-reviewed and held-out dataset exists.

## Acceptance criteria

1. An operator can preview trace selection by profile/time/source/outcome/feedback label/status and see content availability before starting a bounded run.
2. Review status is stored separately from diagnostic feedback labels and evaluation-case existence; legacy traces default to `New`.
3. A trace cannot be silently assigned to multiple simultaneously running jobs; canceled/interrupted runs retain results and status history.
4. Each completed group includes trace references, observable decision-path diagnosis, source/target versions, and an explicit supported-fix/code/data/evidence classification.
5. Group membership is inspectable and editable before patches are proposed.
6. A model-generated patch with an unknown field, unsupported type, invalid canonical reference, invalid enum/language, or out-of-bounds setting is rejected server-side.
7. No more than three distinct candidates are generated per group, and unsupported factual/code changes are reported rather than fabricated as profile patches.
8. Every candidate has an operator-reviewed expectation before replay can count its affected trace as passing.
9. Golden cases are explicit, auditable, and cannot be changed by automated review or candidate generation.
10. Candidate replay shows affected-case and golden-set outcomes side by side; answer string differences alone do not determine pass/fail.
11. A candidate with a regression cannot be silently merged into the automated Dev-draft workflow; conflicts and stale revisions are visible.
12. Accepted candidates merge only into Dev, pass schema validation, and receive a combined replay before being saved through this workflow.
13. No review action activates Dev or promotes Live. Existing activation/promotion/rollback remain explicit operator actions.
14. Review data respects existing content-capture and retention policies and contains no caller identity or hidden reasoning.
15. Job count, input size, model calls, concurrency, and elapsed time are bounded; review work cannot consume all player-facing inference capacity.
16. Restarting the service preserves completed results and marks any active run interrupted and resumable after version revalidation.
17. This feature requires no Main/Live game-server binary, API contract, database, or restart change.

## Risks and open implementation details

- Existing evaluation cases may not have sufficiently precise assertions to form a useful golden set. Phase 1 must report the size and coverage of the set and let operators explicitly curate it; do not claim full regression coverage before that work is done.
- Analysis across Live and Dev may be misleading when bundles or revisions differ. The UI must keep source/target versions prominent and block incompatible canonical targets.
- Local model inference can still delay player answers if concurrency is not enforced at the shared model-call boundary. Implementation must verify actual LM Studio request concurrency behavior and prioritize interactive answers.
- A single user message can resemble multiple known failures. Grouping is advisory; operators can split/merge groups and must review expectations.
- A patch can pass a narrow target case and still be wrong for unseen questions. The golden set and manual review reduce, but do not eliminate, this risk.
- Existing content retention can make a run partially irreproducible. Reports must preserve status/metadata accurately without reconstructing deleted content.

## Decisions fixed by this design

- Operator-triggered in v1; no scheduled automation yet.
- Local LM Studio only.
- Explicit status values `New`, `InReview`, `Resolved`, and `Deferred`, separate from feedback labels and evaluations.
- At most three typed candidates per failure group.
- All automatic changes target Dev; Live is read-only for this workflow.
- Affected-case and protected golden-set replay before candidates can be accepted into a Dev draft.
- No automatic model training, activation, or promotion.
