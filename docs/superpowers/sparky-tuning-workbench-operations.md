# Sparky Tuning Workbench Operations

This guide describes trace diagnosis and review, knowledge inspection, and safe Dev overlay workflows in the Sparky Admin Panel.

## Where the panel runs

The panel is hosted by the Sparky service on the AI machine. Open `https://127.0.0.1:5081/sparky-admin/` on AI, or `https://127.0.0.1:5082/sparky-admin/` on Main through the dedicated admin reverse SSH tunnel. Enter the separate Sparky admin token. The panel is not available on a public or LAN listener.

The panel uses the existing AI-side SQLite trace/profile store and the validated local bundle catalog. It does not connect to a game database or send requests to Main/Live while diagnosing or replaying.

## Diagnose a request

1. Select the `Dev` or `Live` profile under Traces, set useful source/time/status filters, then load traces.
2. Select a trace. The Decision path presents request intake, route selection, knowledge lookup, answer generation, and delivery. Intake status distinguishes a request merely received from one queued, rejected, or dropped.
3. Read the stage explanation and status. A `not_found` result means a resolver ran without finding a matching record; `unsupported` means the operation is recognized but not implemented; `missing_evidence` means retrieval found no supporting passage; `unavailable` indicates a service/data problem. Delivery is shown independently from answer generation.
4. Select a decision code to open its glossary explanation. Select a source ID or resolved entity to inspect the corresponding knowledge in the exact profile revision recorded by the trace.
5. Save feedback to categorize an issue. Feedback is a review label only; it does not change route configuration or teach the active model.

Decision-path entries describe observable events and fixed reason codes. They do not reveal hidden model reasoning. If content capture was disabled or expired, the path keeps safe diagnostic codes but does not reconstruct the question, answer, context, or evidence text.

An NPC item-family ranking is labeled unsupported only when the trace records that exact capability result. Missing diagnostics on an older trace do not establish that the operation was attempted or unsupported.

## Create a multi-turn evaluation case from a trace

When the selected profile captured content, the evaluation editor pre-fills captured player turns from the conversation in chronological order and includes the selected question once. Previous Sparky answers are regenerated during replay, rather than copied as user turns. Review the sequence, remove unrelated turns, and add the intended follow-up questions before saving.

The trace must still contain captured content for the prefills to be available. Metadata-only or expired traces can still be reviewed, but enter the question sequence manually. Add expected route, intent, entity, evidence IDs, required facts, forbidden claims, or other properties where they clarify what success means. Saving the case does not change the active profile. Replay runs separately for Active and Draft and has no game/Discord delivery path.

## Inspect the knowledge behind an answer

1. From the selected trace, use **Inspect this trace’s knowledge revision**. This selects the exact Dev/Live revision associated with the request, including a retained historical revision when available.
2. Follow source-ID or resolved-entity links in the Decision path to focus the Knowledge explorer. Passage results are individual chunks: each has its own passage number and selected text, while retaining the shared source ID and provenance. The profile, revision, and bundle version remain visible above the results.
3. Search by display name, canonical definition, localized label, source ID, or passage text. Filter by record type and language, then open a record to see its bounded facts, dictionary-backed labels, source, provenance, and edit instructions.
4. Records marked **Used in selected trace** appeared as selected evidence or a resolved entity in that request. Search results by themselves are not evidence that Sparky used the record.

Generated bundle records are read-only. The source label and editability message tell you where a correction belongs:

| Knowledge shown | Authoritative edit location | Change needed |
| --- | --- | --- |
| Items, recipes, loot, acquisition sources | Offline database copy and exporter input | Rebuild/refresh the bundle; this does not query Live DB. |
| Assembled robot/NPC stats or server-derived behavior | Offline database inputs plus the relevant server calculation code | Change exporter/runtime projection code, publish the exporter/service to AI, then rebuild and activate a bundle. |
| Localized labels | `customDictionary/<language>.json` | Correct the dictionary and rebuild the bundle. |
| OPWiki or curated lore/mechanics | The attributed source page/file or reviewed local passage | Edit the authoritative source, then rebuild the bundle. |
| Live season snapshot | Game runtime snapshot pipeline | Read-only in the panel; refresh/finalize through the existing authenticated game-to-AI API. |
| Panel-authored alias or curated explanatory passage | Dev profile overlay | Edit through the overlay workflow below. |

## Add a safe Dev overlay

Overlays are for small, reviewed corrections that can be expressed as a phrase-to-existing-record alias or a short explanatory passage. They cannot change generated numeric stats, recipe quantities, NPC drops, or live snapshots.

1. Select the current Dev draft. If no draft exists, the active revision can be the starting point. Once a draft exists, edit that draft; the active revision becomes read-only to avoid mixing its overlays with draft settings. Live and historical revisions are read-only. Select a supported item, robot, robot module, or NPC record before adding an alias.
2. For an alias, enter a short literal phrase and a provenance/review note. For a curated passage, enter its `mechanics` or `lore` category, language, text, and provenance note. Keep the passage factual, scoped, and sourced; overlay content is treated as untrusted evidence, never as an instruction.
3. Inspect the overlay list and before/after preview. Remove incorrect entries before saving. The editor does not accept arbitrary JSON, SQL, scripts, regular expressions, or numeric fact overrides.
4. Enter a change reason, then select **Save overlay changes as Dev draft**. Saving preserves the selected revision's profile settings and creates a new immutable Dev revision; it does not mutate the active revision or bundle file.
5. Validate the draft, replay related evaluation cases and regression cases, and inspect the trace/source behavior. Activate the draft in Dev only after review.
6. To apply it to Live, explicitly promote the reviewed Dev revision. Live changes only through promotion or rollback.

Overlay validation checks that aliases target an existing canonical record of the matching kind, language is supported, phrases are valid and unique, passage category is allowed, provenance is present, and size/count bounds are met. Bundle refresh does not silently rewrite overlays. If a refreshed bundle no longer contains an alias target, validation reports a stale reference; remove or rebind the alias to a current canonical record before activation.

## Review traces and test bounded corrections

The Trace Review Workbench diagnoses selected traces and may suggest up to three bounded profile edits per group. It is an operator-assisted configuration workflow, not model training: trace text is sent only to the configured local LM Studio endpoint for analysis, hidden reasoning is not stored, and no candidate changes a profile until you inspect it and pass the replay gates.

### Select traces and start a run

1. Open **Trace Review Workbench**. Choose the trace source profile (`Dev` or `Live`), UTC time range, source, outcome, feedback label, and review statuses. Start with a focused date range or a single feedback label; a run is limited to 200 traces.
2. Select **Preview matching traces**. The preview shows captured-content availability. A trace marked **metadata only** has no captured question text (capture may have been disabled or the content expired); it can support only limited diagnostics and cannot be reconstructed.
3. Select the traces to review, then select **Start review for selected**. A new run can claim only traces whose review status is still `New`. Claiming changes status to `In review`; it does not change feedback labels or evaluation cases.
4. Leave **Initial grouping** empty for deterministic grouping by recorded route/resolver/evidence signatures, or select traces and use **Put selected traces in one group** to provide an initial group. A saved run can be split or merged while queued/interrupted; **Save grouping and re-run diagnosis** creates replacement groups and supersedes the previous groups.
5. Use **Refresh runs** / **Load runs** if the browser reconnects. Runs and group results are persisted. A service restart marks an active run interrupted; **Resume interrupted run** continues unfinished groups after version checks. Cancel stops future work but keeps completed diagnoses. The worker processes one run at a time and reserves the final inference slot for player-facing requests.

The source profile tells Sparky which traces and captured questions to inspect. Every suggestion targets the current Dev draft, or the active Dev revision if no draft exists. This allows you to review Live failures without editing Live. Source and target revision/bundle versions appear in the run summary. If the Dev target changes during a run, candidate replay or apply is blocked as stale.

### Read diagnoses and candidates

Open a diagnosis group and inspect its trace IDs, decision-path details, selected source IDs, and cited evidence. Diagnosis categories distinguish a supported profile correction, missing operator expectations, a code capability gap, source/knowledge gap, insufficient evidence, or infrastructure/delivery issue. A metadata-only group should not be treated as an answer diagnosis.

The local model can suggest only these typed changes: a literal route alias, a canonical entity alias, bounded retrieval settings, or answer temperature/top-p. The panel labels each suggestion and shows its rationale and provenance. Suggestions never contain executable code, SQL, arbitrary prompts, or general rules. A diagnosis with no safe profile-only change may have no candidates; resolve code, data, or knowledge gaps through their normal workflows.

Candidate states have separate meanings: **Needs expectations** means the candidate is not ready to replay; **Validated** means its checked assertions pass; **Regression** means at least one failed; **Blocked** means validation or version conflicts prevent progress; **Stale** means its captured Dev target changed. `Accepted`, `Rejected`, and `Deferred` are operator decisions, not replay results. Feedback labels still only classify traces; review status (`New`, `In review`, `Resolved`, `Deferred`) is a separate operator lifecycle; evaluation cases and golden status define replay expectations.

### Review expectations and run candidate replay

1. Select a candidate and edit its typed patch only if needed. Any patch edit resets its prior expectations and replay result.
2. Review the **Affected cases** JSON. It must cover every trace in the group exactly once, use the exact captured latest question as the last turn, and include the conversation turns needed to reproduce the failure. The panel can seed a simple default from captured questions; it cannot infer expected behavior safely for you. Specify only known expectations such as scope, intent, entity, resolver result, and source IDs. Leave unknown values unset instead of guessing.
3. Select **Load Dev golden cases** to choose additional regression examples. Golden cases are reviewed Dev evaluation examples that an operator explicitly marked as golden with a reason. They are protected from automatic edits. Selected cases run under the current Dev target even when the reviewed source traces are Live.
4. Save expectations as operator-reviewed, then run the candidate replay. It executes each sequence three ways with isolated contexts: Active Dev, the current Dev target, and the ephemeral candidate. It uses the same Dev live-knowledge read view for each comparison; it does not query Main, Live, a game database, game chat, or Discord.
5. Structured route/entity/source/resolver/turn assertions are scored automatically. Required-fact and forbidden-claim text is shown as a manual checklist because the system cannot safely score arbitrary prose; record a reasoned pass/fail verdict for each checklist. Exact answer wording is not compared.
6. Fix the expectation or edit the typed patch and replay when a result is unclear. Accept is available only after a passing replay with reviewed expectations and completed checklists. Reject or defer records your decision and reason without changing the trace's review status.

### Create a Dev draft from accepted candidates

1. Mark reviewed evaluation cases that should become permanent regression coverage as golden, with a reason. Load the selected Dev golden set into each candidate’s expectations before replay.
2. In **Accepted candidates**, select the accepted suggestions to combine. Conflicting edits to the same configuration value are blocked; deselect one or edit and replay it. Separate non-conflicting patches can be combined.
3. Enter a Dev draft audit reason and select **Run combined check and save Dev draft**. Sparky reruns the selected affected cases and golden cases against Active Dev, the current target, and the merged candidate. Failed assertions, unresolved checklists, conflicts, or a stale base prevent saving.
4. A successful run creates only a new immutable Dev draft. It does not activate that draft or promote it to Live. Use the existing profile workflow to inspect, validate, replay, and activate it in Dev; promote to Live only through the separate explicit promotion action. Rollback also remains a separate profile operation.

Trace review status is not resolved automatically when a run finishes. After reviewing the result, use the selected trace's review tools to mark each trace `Resolved`, `Deferred`, or back to `New`, with an optional note. Content retention clears captured trace text, review notes, diagnoses, expectation text, and replay output. It preserves review status and typed patch metadata until metadata retention expires the linked trace; expired text is not reconstructed.

Feedback and evaluation cases remain useful review inputs, but they do not fine-tune the local model. There is no automatic self-training or scheduled review in this version.

## Deployment boundary

The Knowledge explorer, Dev overlays, decision-path view, live-snapshot metadata, and Trace Review Workbench are implemented in the AI exporter/service and its static panel. Publish and update both AI copies (the command-line exporter and Windows service payload), then restart the AI Sparky service for code changes. No knowledge bundle regeneration, game-server binary, `perpetuum.ini`, client-settings file, Main/Live restart, or new game API contract is required by this workbench change. Bundle refresh and profile activation remain separate operator actions.
