# Sparky Tuning Workbench Operations

This guide describes the trace diagnosis, knowledge inspection, and safe Dev overlay workflow in the Sparky Admin Panel.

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

## Feedback and future correction suggestions

Feedback and evaluation cases are reviewed data, not automatic model training. The current panel does not fine-tune the local model or apply changes from a trace. A future suggestion workflow may group repeated failures and propose an allowlisted route alias, entity alias, retrieval setting, or style example with its supporting traces and a reviewable diff. Such suggestions must remain inactive until an operator validates, replays, and explicitly activates/promotes them.

## Deployment boundary

The Knowledge explorer, Dev overlays, decision-path view, and live-snapshot metadata are implemented in the AI exporter/service and its static panel. Publish and update both AI copies (the command-line exporter and Windows service payload), then restart the AI Sparky service for code changes. No game-server binary, `perpetuum.ini`, client-settings file, Main/Live restart, or new game API contract is required by this workbench change. Bundle refresh and profile activation remain separate operator actions.
