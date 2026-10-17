# Sparky Structured Extension Knowledge Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add localized, grounded extension facts, prerequisite lookup, contextual follow-ups, and comparisons to Sparky's offline knowledge bundle.

**Architecture:** Export public active extensions from Main's offline database snapshot, resolving names and descriptions from custom dictionaries and interpreting aggregate effects through server formula rules. Add a deterministic extension resolver and comparison adapter to Sparky's existing answer pipeline; let the LLM phrase validated facts without supplying values. Keep existing bundle versions loadable for rollback.

**Tech Stack:** .NET 8, C# 12, ASP.NET Core, Autofac `OfflineContentRuntime`, server `IExtensionReader`, aggregate-field metadata, custom dictionaries, JSON knowledge bundles, existing Sparky Dev/Live profiles and Admin Panel.

**Spec:** `docs/superpowers/specs/2026-10-17-sparky-extension-knowledge-design.md`

## Global Constraints

- Build from Main's local database snapshot and game-content files; never connect to the Live database.
- Export only active and player-visible extensions; exclude hidden and inactive records.
- Apply the server's aggregate formula and `ItemPropertyModifier.NormalizeExtensionBonus` behavior; do not treat every stored bonus as a percentage.
- Never export account or character IDs, learned extension levels, progression history, or character-derived values.
- Never show extension IDs, aggregate IDs, enum names, definition keys, or untranslated dictionary keys to players.
- Omit localized names, descriptions, effect labels, units, and prerequisite links when their translation is missing; do not fabricate translations.
- Preserve older Sparky bundle schemas for rollback; update the AI Sparky CLI and service before uploading a bundle with the new schema.
- No Live or Main game-server executable, configuration, database connection, or installer update is expected.
- Preserve existing working-tree changes and add only this feature's implementation files; do not commit unless the user asks.
- Do not add or run automated tests in this implementation unless the user separately asks. Use the established bundle build/validation and the later Dev-profile review workflow for manual acceptance.

## Review Focus

During later Dev-profile review, pay particular attention to these cases and the owning tasks:

1. A formula is `Inverse`, has a non-positive or extreme bonus, or reaches the server clamp: Task 2 must export only the normalized server effect, not the raw scalar.
2. An extension is active but hidden, or its name/field/unit is untranslated: Tasks 2 and 3 must omit it from that language's player-facing result without leaking internal identifiers.
3. A prerequisite points to a filtered/missing extension or forms a cycle: Task 2 must avoid invalid links and Task 3 must not recurse forever or invent a prerequisite.
4. A localized name matches another extension or another entity: Tasks 1 and 3 must report ambiguity and ask the player to select a candidate.
5. A follow-up such as “and prerequisites?” refers to a prior extension while another item or robot was discussed nearby: Tasks 4 and 5 must use the current bounded conversation context or clarify, never silently reuse the wrong entity.

---

## File Map

### Exported bundle and offline builder

- Modify `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeBundle.cs` to define extension records, localized views, schema 7 validation, and backward-compatible defaults for schemas 1 through 6.
- Create `src/Perpetuum.ItemStatsExporter/SparkyExtensionKnowledge.cs` for the extension bundle record types and resolved-answer fact models.
- Create `src/Perpetuum.ItemStatsExporter/SparkyExtensionKnowledgeBuilder.cs` to project `IExtensionReader` definitions, prerequisite relationships, dictionary translations, aggregate metadata, and server-normalized effects.
- Modify `src/Perpetuum.ItemStatsExporter/Program.cs` to invoke the builder in the offline runtime, attach extension records to new bundle builds, and report extension counts and skipped-record diagnostics.
- Update `SparkyAliasCatalog` in `SparkyKnowledgeBundle.cs` so localized extension aliases and ambiguity validation include the new catalog.

### Request interpretation, lookup, and comparison

- Modify `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs` to add `StructuredExtension`, extension focus values, and bounded follow-up interpretation.
- Create `src/Perpetuum.ItemStatsExporter/SparkyExtensionIntentResolver.cs` for code-owned cue correction based on extension names, aggregate labels, and extension-specific questions.
- Create `src/Perpetuum.ItemStatsExporter/SparkyExtensionLookup.cs` for localized/English exact and normalized lookup, effect-field lookup, prerequisite projection, ambiguity handling, and structured comparison facts.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs` to resolve extension facts before prose retrieval and to return clarifications for missing or ambiguous matches.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyComparisonSubjectResolver.cs`, and create `src/Perpetuum.ItemStatsExporter/SparkyExtensionComparisonResolver.cs`, to route named extension comparisons through the existing comparison coordinator.
- Modify `src/Perpetuum.ItemStatsExporter/SparkyScopePolicy.cs` and `SparkyConversationUpdateFactory.cs` so extension requests are treated as in-game mechanics and successful extension answers keep usable follow-up context.

### Admin tuning and documentation

- Modify `src/Perpetuum.ItemStatsExporter/SparkyAdminGlossary.cs` and `wwwroot/sparky-admin/app.js` to expose intent/focus values in route rules, evaluation choices, trace glossary, and panel dropdowns. `SparkyProfileValidator`, `SparkyEvaluationValidator`, and `SparkyTraceEventValidator` validate enum values dynamically, so modify them only if implementation inspection finds a separate hard-coded allowlist.
- Update `src/Perpetuum.ItemStatsExporter/README.md` with the schema, offline build, privacy boundary, and activation order.
- Update `docs/codebase/ARCHITECTURE.md` and `docs/codebase/INTEGRATIONS.md` only if the final extension resolver adds a new stable architecture/integration boundary.

## Interfaces

Define these contracts before wiring callers to them. Adjust optional property naming to match existing JSON conventions, but keep the meanings stable:

```csharp
internal sealed record SparkyExtensionRecord(
    int ExtensionId,
    string DefinitionName,
    int Rank,
    IReadOnlyList<SparkyExtensionPrerequisite> Prerequisites,
    IReadOnlyDictionary<int, SparkyLocalizedExtensionView> LocalizedViews);

internal sealed record SparkyExtensionPrerequisite(int ExtensionId, int RequiredLevel);

internal sealed record SparkyLocalizedExtensionView(
    string? DisplayName,
    string? Description,
    SparkyExtensionEffectView? Effect);

internal sealed record SparkyExtensionEffectView(
    int AggregateFieldId,
    string Formula,
    double PerLevelContribution,
    double? NormalizedMultiplier,
    string FieldLabel,
    string? Unit,
    int Digits);

internal enum SparkyExtensionQuestionFocus
{
    Details,
    Effect,
    Prerequisites,
    Compare
}

internal sealed record SparkyExtensionAnswerFacts(
    string ExtensionName,
    SparkyExtensionQuestionFocus Focus,
    int Rank,
    string? Description,
    SparkyExtensionEffectView? Effect,
    IReadOnlyList<SparkyExtensionPrerequisiteFact> Prerequisites,
    bool PrerequisiteListIncomplete = false);

internal sealed record SparkyExtensionPrerequisiteFact(string ExtensionName, int RequiredLevel);
```

The exporter owns translation and formula projection. The runtime resolver must validate the requested language view before constructing answer facts. `ExtensionId`, `DefinitionName`, aggregate IDs, and enum strings are internal linking/validation fields; do not place them in the model's player-facing fact text.

---

### Task 1: Add the extension section and schema 7 validation

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeBundle.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyExtensionKnowledge.cs`

**Consumes:** Current schema-6 bundle conventions, localized language IDs, current alias validation.
**Produces:** A schema-7 bundle with a typed `Extensions` section; schemas 1–6 still load with an empty section.

- [x] Add the extension record and localized fact models from the Interfaces section to `SparkyExtensionKnowledge.cs`.
- [x] Add `Extensions` to `SparkyKnowledgeBundle`, defaulting to an empty list so schemas 1–6 deserialize safely.
- [x] Advance `CurrentSchemaVersion` to 7 and accept only versions 1 through 7; require the extension section for schema 7 and keep existing section rules intact for older versions.
- [x] Validate unique positive internal extension IDs and unique definition names; require all bundle language IDs to have localized-view entries, while allowing an individual name, description, or effect to be absent when that language lacks a translation.
- [x] Validate prerequisite IDs and levels, reject self-links, and reject dangling prerequisite references; the builder must omit a prerequisite relationship if its target is hidden, inactive, or otherwise excluded from the exported visible catalog. Leave cycle-safe traversal to the builder/resolver rather than recursively validating without bounds.
- [x] Validate effect formula names, finite contributions/multipliers, positive aggregate field IDs, safe translated labels/units, and the consistency between `Formula` and `NormalizedMultiplier`.
- [x] Include localized extension aliases in ambiguity-index recomputation for schema 7 and confirm prior schemas do not acquire new required data.

### Task 2: Build localized extension facts from the offline game snapshot

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyExtensionKnowledgeBuilder.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/Program.cs`
- Reference: `src/Perpetuum/Services/ExtensionService/ExtensionReader.cs`
- Reference: `src/Perpetuum/Services/ExtensionService/ExtensionInfo.cs`
- Reference: `src/Perpetuum/Items/ItemPropertyModifier.cs`
- Reference: `src/Perpetuum.ItemStatsExporter/SparkyRobotKnowledgeBuilder.cs`

**Consumes:** `IExtensionReader`, `SparkyDictionaryCatalog`, `AggregateFieldMetadata`, and the same offline database snapshot used by existing item/robot exports.
**Produces:** `SparkyExtensionKnowledgeExport` containing player-visible extension records, skipped counts, and non-sensitive build diagnostics.

- [x] Enumerate `IExtensionReader.GetExtensions()` and exclude `ExtensionInfo.hidden` entries; the reader already filters inactive definitions. Do not query account or character extension tables.
- [x] Treat `ExtensionInfo.name` and its `_desc` companion as dictionary keys. Resolve each supported language independently; do not fall back to an unrelated translated string when the key is absent.
- [x] Project rank and direct `RequiredExtensions` into the bundle. Keep database IDs only for internal references; omit a prerequisite relationship when its target is filtered from the visible catalog, and omit only that language's localized prerequisite display when the target has no translated name.
- [x] For a non-null `aggregateField`, require a valid enum and aggregate metadata, a translated field label, and a translated unit when the field uses one. Omit only the unavailable effect view when required display metadata is missing.
- [x] Apply the same normalization semantics as `ItemPropertyModifier.NormalizeExtensionBonus`: Add uses additive contribution; Modifier adds the raw extension contribution to the multiplier baseline; Inverse applies `1 / (value + 1)` and the server's `0.1` lower clamp. Confirm supported extension levels from server rules before projecting cumulative level examples; never imply a compounded per-level multiplier when the server sums extension bonuses before normalization.
- [x] For extensions without aggregate targets, retain only their cleaned, bounded localized descriptions. Strip supported client/wiki markup, and omit unresolved `{%BONUS...%}` fragments unless their exact substitution is verified against the structured effect.
- [x] In `Program.BuildKnowledgeBundle`, call the builder with the existing offline `IExtensionReader`, dictionary catalog, and aggregate metadata; attach `Extensions` and include the count in build and validation summaries.
- [x] Seed the bundle content revision/version from extension records and their source metadata so an extension or prerequisite change creates a new bundle version.

### Task 3: Resolve extension details, effects, and prerequisites deterministically

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyExtensionLookup.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyExtensionIntentResolver.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyScopePolicy.cs`

**Consumes:** The validated schema-7 extension catalog, caller language, original wording, interpreter English query, and existing bounded context.
**Produces:** `SparkyExtensionLookupResult` with `found`, `ambiguous`, or `not_found` status and grounded answer facts/candidates.

- [x] Add `StructuredExtension` to `SparkyIntent`; add `SparkyExtensionQuestionFocus` to the interpretation record and parse only `Details`, `Effect`, `Prerequisites`, or `Compare` when this intent is selected. Extend the requested-answer-type allowlist with `ExtensionDetails`, `ExtensionEffect`, and `ExtensionPrerequisites`, and ensure contextualized-search-query and follow-up-intent allowlists accept the new intent.
- [x] Update the interpreter prompt/schema/parser so extension questions use the new route, while cue correction remains code-owned and can override an unsupported or incorrect model proposal.
- [x] Add deterministic cues for “what does this extension do,” per-level effect/stat questions, prerequisite questions, “which extension affects [translated field],” and extension comparisons.
- [x] Resolve candidates using the original caller wording and English search query against supported localized display names and their normalized forms. Return ambiguity when more than one candidate remains; never choose by rank or arbitrary catalog order.
- [x] Implement bounded prerequisite traversal with a visited set, duplicate suppression, and maximum depth/count. Direct prerequisites are returned by default; return the chain only when requested or clearly implied.
- [x] Add extension lookup to `SparkyAnswerRouter` before general lore retrieval. For a found record, provide only the requested localized facts; for missing language labels, clarify in the caller's language and request the English extension name when useful.
- [x] Classify `StructuredExtension` as in-game mechanics in `SparkyScopePolicy`. Do not bypass the existing real-world politics/sensitive-topic checks.
- [x] Preserve candidate names as user-visible localized names only; keep internal IDs and missing translation keys out of clarification responses and logs.

### Task 4: Add extension comparisons and contextual follow-ups

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyExtensionComparisonResolver.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyComparisonSubjectResolver.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyComparisonCoordinator.cs` only if an extension-specific normalized effect needs a shared comparison helper.
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyConversationUpdateFactory.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`

**Consumes:** Two deterministically resolved extensions and their localized, formula-aware effects.
**Produces:** Same-field numeric comparisons or an explicit “not comparable as one stronger/better score” outcome.

- [x] Add extension mentions to comparison-subject extraction using the same localized name resolver as direct extension lookup.
- [x] Implement the `Extension` domain adapter for `SparkyComparisonCoordinator`; compare values only when aggregate field, formula semantics, unit, and normalization basis are compatible.
- [x] For a broad comparison, show common compatible effect facts. If the extensions affect different fields, present each effect separately and do not claim either is universally better.
- [x] When the player asks which is “better” without a compatible shared effect or an explicit metric, return `needs_criterion` and ask what outcome they care about.
- [x] Preserve extension identity through the existing bounded conversation history and clarification candidate flow so “what about its prerequisites?” and “which one has the larger bonus?” resolve only when the previous turn identifies the extension or pair unambiguously.
- [x] Keep the current game API request contract unchanged; do not add player IDs or persistent profile data for extension context.

### Task 5: Integrate model facts and Admin Panel route vocabulary

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyConversationUpdateFactory.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAdminGlossary.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`

**Consumes:** Grounded extension lookup/comparison results and existing profile, trace, and UI configuration contracts.
**Produces:** Natural answers from verified extension facts and an Admin Panel that can display/configure the new intent without invalidating existing profiles.

- [x] Add extension facts to the answer prompt as trusted structured evidence; clearly distinguish additive contribution, multiplier, and inverse result so the model cannot rewrite raw values as percentages.
- [x] Keep missing/ambiguous/untranslated lookup responses on the existing clarification path; use fallback response templates only for unavailable model service, consistent with the approved persona behavior.
- [x] Add `StructuredExtension` and its focus names to Admin Panel glossary choices/descriptions and JavaScript intent dropdowns. Confirm the existing enum-driven profile, evaluation, and trace validators accept it without loosening their other restrictions.
- [x] Ensure old persisted Dev/Live profile revisions that do not mention the new intent remain valid and preserve their current route behavior.
- [x] Record extension resolver category/outcome and selected extension/source references using the existing privacy-safe trace fields; do not add raw caller identity or character progression details.

### Task 6: Document bundle generation and deployment order

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/README.md`
- Modify: `docs/codebase/ARCHITECTURE.md` only if the extension resolver becomes a stable documented subsystem.
- Modify: `docs/codebase/INTEGRATIONS.md` only if a new external/runtime boundary is introduced.

- [x] Document the offline extension sources, visible/hidden filtering, localized omission rule, formula handling, and explicit exclusion of account/character extension state.
- [x] Document that new schema 7 bundles require both Main's updated bundle builder and the updated CLI/service files on AI, with the AI service updated before staging/activating the schema-7 bundle.
- [x] Document that a replacement bundle preserves all existing knowledge sections and that Live activation still requires explicit promotion from the Admin Panel.
- [x] Provide the eventual Dev review prompts: extension effect and rank, direct/full prerequisites, effect-field search, two comparable extensions, incomparable “better” request, follow-up pronoun, missing translation, and hidden/inactive extension exclusion.
- [x] Verify the command-line bundle validator/build workflow is the documented one already used by the operator; no Live game-server update or settings merge should appear in the deployment steps.

---


## Execution status

Implementation tasks are complete. The ItemStatsExporter Release build succeeded, and the existing schema 6 bundle validated under the updated runtime. A fresh schema 7 bundle build was attempted from Main's offline data paths but stopped during OfflineContentRuntime.Initialize at EntityDefaultReader.LoadAll with a SQL connection-pool timeout; the extension builder was not reached and no new bundle was produced. Automated tests were not added or run, per the plan. No game-server deployment or commit was performed.
## Implementation handoff

Work in the current checkout and preserve its unrelated existing changes. Keep the implementation limited to extension records, routing, comparison, context, and required documentation. Do not update Live game-server binaries or settings. Before any implementation, wait for user approval of this plan.
