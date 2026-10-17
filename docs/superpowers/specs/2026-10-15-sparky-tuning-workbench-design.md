# Sparky Tuning Workbench Design

**Status:** Approved for implementation planning
**Date:** 2026-10-15

## Goal

Make routine Sparky troubleshooting and correction a guided Admin Panel workflow. The operator should be able to understand the panel's terminology, inspect the decisions and knowledge behind an answer, make a supported correction in a Dev draft, and verify it with replay without exporting a trace and sending it elsewhere for diagnosis.

The workflow should make the boundary between panel-tunable behavior and a missing code capability explicit. Configuration must never appear to fix behavior that the deployed resolver does not support.

## Context

The current panel already provides traces, feedback labels, route aliases, evaluation cases, profile revisions, and Active-versus-Draft replay. Operators currently have to understand how to connect these separate tools. A trace can show `StructuredItem / HighestNpcLoot` and `not_found`, but it does not explain that the resolver tried to identify one exact item and cannot yet aggregate over a family such as “common kernels.”

The latest example trace completed delivery successfully. Its failure occurred inside structured item-origin resolution: the route was corrected to `HighestNpcLoot`, but resolving “common kernels” as one item returned `not_found`. This is a capability gap, not a Discord/game delivery problem. The current resolver expects one canonical item before ranking NPC loot.

## Design principles

- Keep diagnosis and correction in the local Admin Panel on AI, accessible from Main through the existing dedicated admin reverse tunnel.
- Keep Dev and Live isolated. Corrections are authored and replayed in Dev; Live changes only through explicit promotion.
- Explain each trace using observable pipeline results: interpretation, effective route, entity resolution, source selection, resolver outcome, answer status, and delivery status.
- Explain every operator-selectable scope, intent, focus, outcome, and expectation field in plain language, with a short example where useful.
- Show the chosen route and evidence path visually, including the decision and logged reason at each stage. Show observable decisions only; never expose hidden model reasoning.
- Let operators browse the exact knowledge revision used by a trace, its canonical records, localized labels, and provenance. Clearly show whether each source is editable in the panel or must be changed at its source.
- Keep generated bundle content immutable. Panel-authored corrections are versioned overlays with provenance, validation, preview, and Dev/Live isolation.
- Distinguish a tunable configuration miss from a code capability gap. Do not offer a misleading alias field when the resolver needs a new operation.
- Corrections are typed, validated data in immutable profile revisions. No scripts, SQL, arbitrary code, shell access, or unrestricted regular expressions.
- A correction does not become active just because feedback was saved. The operator reviews the diff, validates, replays, activates Dev, and chooses whether to promote.
- Preserve evidence and provenance for proposed changes. Do not treat player text or model-generated suggestions as trusted facts.
- Keep player/account/character IDs, Discord user IDs, credentials, and hidden model reasoning out of correction records.

## Topology and change boundary

The workbench runs within the Sparky service and Admin Panel on AI. It uses the existing trace/profile/evaluation stores. It never reads Main or Live game databases and never issues a game-server request during diagnosis or replay.

The workbench and any new resolver capability are AI-side changes. The game API request/response contract and game-server integration remain unchanged, so the Main or Live game-server binaries do not need an update for this feature. Updating the AI service and command-line exporter may still be required when a new server-side answer capability is added; ordinary profile corrections should not require a service restart or republish.

## Operator workflow

### 1. Find and inspect the request

1. Open the panel locally on AI at `https://127.0.0.1:5081/sparky-admin/`, or from Main at `https://127.0.0.1:5082/sparky-admin/` while the admin tunnel is available.
2. Connect with the independent Sparky admin token.
3. In **Traces**, choose the profile (`Dev` for Main testing; `Live` for VDI), set a recent UTC range, and filter by source, outcome, or feedback label if useful.
4. Select the request. The diagnosis view presents the user question and answer only when that profile captured content and retention has not expired. Metadata remains available without content capture.
5. Read the visual route and evidence path. Each stage shows its input, selected output, decision reason, and status: request/delivery, parsed scope/intent/focus, rule or context override, canonical entity/candidates, query, selected knowledge, resolver result, model result, and profile/bundle/revision versions.
6. Open any selected knowledge node to inspect the exact record or passage used, including source, locale, and relevant facts. The panel distinguishes evidence actually used from related records that were merely candidates.

The view should lead with a plain-language diagnosis such as: “The request reached the item-origin resolver. It interpreted `HighestNpcLoot`, but could not resolve ‘common kernels’ as one item. This resolver currently needs a single canonical item; it does not support item-family aggregation.” It must not claim the model failed when no answer-generation call was made.

### Choice descriptions and glossary

Every dropdown, filter, correction type, replay expectation, status, scope, intent, focus, and resolver outcome must have an adjacent description or help affordance. Descriptions state what the option means, when to choose it, and give an example question or value. The same terms link to a searchable in-panel glossary so the operator does not have to infer terms such as `MechanicsLore`, `HighestNpcLoot`, `Required facts`, or `Resolver outcome` from names alone.

Descriptions must distinguish similar concepts. For example, scope describes whether a question is within the game domain; intent describes which kind of answer path is requested; focus narrows the operation within a domain; resolver outcome describes whether that operation found usable facts. The UI must not use “route” as an unexplained synonym for all four.

### Knowledge explorer and safe editing

Add a **Knowledge** view that can browse the active or draft bundle by category and search by canonical name, translated name, definition name, source ID, or phrase. It shows the selected profile/revision/bundle version at all times. For each record, show localized labels and facts, the source and provenance, and whether the content was used in a selected trace.

The explorer classifies content by source and editing path:

- **Database/export facts** (item/robot/NPC statistics, recipes, loot, spawns, acquisition sources): inspect in the panel, but change the local source database and rebuild/validate the bundle. The panel must not silently mutate generated facts.
- **Server-code-derived behavior**: show the code-derived source/version where available and mark behavior as requiring an AI service/exporter capability update.
- **Custom-dictionary labels**: show the dictionary key and selected locale; change the local dictionary and rebuild the bundle.
- **Lore and OPWiki passages**: show source ID, language, attribution, and the captured passage. The original repository/file remains authoritative.
- **Live snapshots**: show provider, capture time, freshness, and profile; these are read-only because they originate from the game runtime.
- **Panel-authored overlays**: editable in a Dev draft. Initial overlay types are phrase/entity aliases and curated explanatory passages with language and source/provenance notes. Add typed item/robot/NPC group overlays only when the deployed resolver supports the corresponding operation and defines its semantics.

The editor creates a separate, immutable, profile-versioned overlay; it never edits an uploaded bundle file in place. The preview shows the base knowledge beside the overlay and identifies any conflict or superseded value. Every factual passage requires a source/provenance note. Overlay text remains untrusted evidence, not an instruction. Bundle refreshes revalidate overlays against canonical references and flag missing/changed references for review instead of silently dropping them.

The initial editor does not permit direct edits to generated numeric stats, recipes, NPC drop quantities, or runtime snapshots. If a generated fact is wrong, the panel points to its source and provides a correction/evaluation case path. Direct fact overrides can be designed later with explicit evidence and conflict handling if source correction is not practical.

### 2. Record what was wrong

Use **Add correction case** from the trace. The panel prepopulates the question, profile, route, resolver result, and bundle/revision references. The operator chooses the observed issue and enters the intended behavior or expected result. Saving creates a reviewed evaluation case and feedback entry; it does not alter the active profile.

For a conversation, include the preceding turns and clarification choices in order. Expected assertions should be concrete where possible: route, canonical entity/group, evidence IDs, required facts, forbidden claims, or response properties. The panel should warn when the trace lacks captured content required to create a complete case.

### 3. Apply a supported correction

Choose **Create Dev correction**. The diagnosis determines which typed editor is available:

- **Route correction:** add a phrase alias, intent/focus, language, priority, and exclusions using the existing bounded alias model.
- **Entity correction:** map a player phrase to an existing canonical entity from the selected bundle. Store the canonical definition name/record reference, not a display string as fact.
- **Knowledge group correction:** define a named group using canonical bundle entities and phrase aliases only for a supported group operation. The UI must state the operation and aggregation semantics (for example, membership lookup versus quantity ranking) before the group can be saved.
- **Retrieval correction:** tune supported source category, phrase, or ranking settings; never add unsupported evidence or invent source IDs.
- **Answer-style correction:** adjust the bounded persona/style guidance without weakening grounding or safety rules.

If the observed behavior requires an unimplemented operation, the diagnosis shows **Code capability required**, explains the missing operation, and offers to save the trace as an evaluation case. It must not imply that route aliases alone can fix a resolver that requires group aggregation. The first implementation may report such a capability gap before all typed editors exist.

### 4. Validate and replay

1. Save the correction to a Dev draft and review the before/after diff.
2. Validate the draft. Invalid entries leave the active revision untouched.
3. Select the related evaluation cases and run Active-versus-Draft replay.
4. Review each turn's effective route, entity/group resolution, source IDs, resolver outcome, answer, and required/forbidden expectations. Add adjacent cases to detect accidental regressions.
5. Activate the Dev revision only after the replay matches the intended behavior. Test through Main if the change affects real game or Discord traffic.
6. Promote to Live only after the operator has reviewed the exact Dev revision and explicitly confirms promotion. Use rollback if Live behavior regresses.

Replay never posts to chat, emails a character, contacts the Live game server, or reads a live database. It uses the selected profile bundle and a bounded captured/synthetic context only.

## First implementation slice

The first slice should make traces and knowledge understandable, then connect the existing correction features:

1. Add plain-language help for every operator-facing enum and expectation field, plus an in-panel glossary with examples.
2. Add a visual **Decision path** to trace details. Use structured events and deterministic explanations; display parsed versus effective route, override reason, entity lookup, selected evidence, resolver result, model status, and delivery. Add structured reason codes where the current trace does not distinguish known failure causes. Do not expose chain-of-thought.
3. Add a **Knowledge** explorer for the exact selected profile/bundle and the source classifications above. Start read-only for generated bundle data and show provenance and localization keys.
4. Add safe Dev overlay editing for aliases and curated explanatory passages, with immutable revisions, validation, before/after preview, audit reason, and replay integration. Do not edit bundle files or source DB facts in place.
5. Add a **Create evaluation/correction from trace** action that carries the trace into the existing reviewed-case editor and then into an appropriate typed editor. If the trace needs an unsupported operation, save it as a capability request and state what code change is missing.
6. Add an operator guide at `docs/superpowers/sparky-tuning-workbench-operations.md` with exact navigation, glossary, decision-path reading examples, knowledge-source/editability rules, Dev/Live safety, capture/retention, replay, activation, promotion, rollback, and capability boundaries.

Later slices can add safe, typed entity groups and domain adapters (items, robots, NPCs, lore, and live facts). Each adapter must specify its canonical entity references, allowed operators, aggregation semantics, diagnostics, and replay properties before exposing those settings in the panel.

## Future automatic correction and learning roadmap

“Learning” should begin as controlled correction-data improvement, not online modification of model weights:

### Stage A — capture reviewed corrections

Extend feedback so an operator can record the intended interpretation/entity/source/facts or a corrected answer, with provenance to the trace and an explicit privacy review. Store corrections separately from raw requests and add them to the evaluation corpus only after review.

### Stage B — automatically suggest typed patches

Use the local model to group repeated failed traces and propose a patch only within an allowlisted correction schema (route alias, entity alias, group membership, supported retrieval setting, or style example). Each suggestion includes the traces/evaluation cases that motivated it, canonical bundle records, confidence, and a diff. The model cannot directly edit active profiles, create arbitrary code, invent bundle facts, or promote to Live.

The operator can accept a suggestion into a Dev draft, edit it, and replay all related cases plus regression cases. Rejected suggestions can be marked with a reason so the same unsupported change is less likely to be proposed again.

### Stage C — optional offline model fine-tuning

Only consider fine-tuning after the reviewed dataset is large, diverse, privacy-filtered, and stable. Keep a fixed held-out evaluation set, compare the candidate model with the current model on routing, grounding, multilingual behavior, and persona, then select the model through the normal Dev revision workflow. No continuous/online weight updates and no automatic Live model switch.

Automation can create or update a **Draft suggestion** and evaluation cases, but it must not activate Dev or promote Live without a separate explicit operator action. This keeps correction turnaround fast without allowing one mistaken player message or model hallucination to become a shared rule.

## Security, privacy, and resource constraints

- Keep the existing separate panel listener, admin token, HTTPS certificate validation, loopback-only binding, and restricted reverse SSH tunnel.
- Apply current content-capture and retention settings. Do not show or store question/answer content that was not captured or has expired.
- Bound suggestion inputs by trace count, text size, model time, and per-profile concurrency. Run suggestions on AI's local LM Studio only.
- Treat captured player messages, lore text, and model output as untrusted data. Suggestions must cite canonical bundle references and cannot alter safety policy.
- Preserve Live isolation and keep Dev background replay/suggestion work from consuming unbounded inference capacity needed by Live.

## Acceptance criteria

1. Each selectable operator concept has a plain-language description and example; the glossary explains differences among scope, intent, focus, resolver outcome, and evidence source.
2. An operator can follow a trace's visual decision path from ingress to delivery and see the route decision, any override, knowledge selected, and logged reason without exporting a trace.
3. The path distinguishes a not-found lookup from model unavailability, unsupported routing, missing evidence, and failed delivery.
4. The current “Which NPC drops more common kernels?” trace is diagnosed as an unsupported item-group aggregation after `HighestNpcLoot` routing, rather than blamed on Discord, the model, or the knowledge bundle without evidence.
5. Selecting a knowledge node shows the exact bundle/profile version, canonical record or passage, locale, source/provenance, and whether it contributed to the answer.
6. Generated DB-backed facts, dictionary labels, source repositories, and live snapshots are clearly marked with their actual editing path; panel edits never mutate bundle or database files in place.
7. An operator can create a provenance-noted alias or explanatory passage in a Dev overlay, review its diff, validate it, and replay related cases without changing the active revision.
8. A trace can be saved as a reviewed one-turn or multi-turn evaluation case without manually copying its question and available context.
9. Replay displays route, resolved entity/group, selected sources, resolver outcome, and answer side by side for Active and Draft.
10. The panel clearly labels unsupported behavior as requiring an AI-service capability update; it never accepts a no-op setting as a working fix.
11. The operator guide describes the complete workflow, glossary, decision-path interpretation, knowledge editing limits, profile selection, content-capture caveats, replay, Dev activation, explicit Live promotion, rollback, and code-update boundary.
12. Future model suggestions are typed drafts with provenance and evaluation cases; they cannot activate or promote changes automatically.
13. No game-server binary/configuration update or Live server restart is required for the panel-only first slice. Additional trace diagnostics or a new resolver operation require an AI service/exporter update; no game API contract change is planned.

## Out of scope

- Arbitrary user-defined executable rules, SQL, scripts, or unrestricted regex.
- Automatic model-weight changes, online training, automatic Dev activation, or automatic Live promotion.
- Direct automatic factual edits to a knowledge bundle without canonical-source validation.
- Live database access, caller identity storage, or linking a Discord account to a game character.
- New game-server request/response protocol or delivery behavior.

## Review note

This design builds on the existing Admin Panel and the trace schema already in the repository. The first slice is intentionally diagnostic and workflow-oriented. Item-family aggregation remains a separate capability: it requires explicit definition of canonical group membership and ranking semantics before it can be configured safely.
