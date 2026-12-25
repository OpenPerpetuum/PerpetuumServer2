# Sparky Structured Extension Knowledge

**Status:** Approved by user on 2026-10-17

## Goal

Let players ask natural questions about public game extensions and receive accurate, localized facts about what an extension does, its rank, its prerequisites, and how its effect changes per level. Support follow-up questions and comparisons without requiring the model to invent or calculate game values.

Examples:

- “What does Improved missile falloff do?”
- “How much does each level improve it?”
- “What do I need before I can train it?”
- “Compare Drones weapons damage and Drones mechanics.”
- “Which extension improves remote control range?”

This extends the current versioned knowledge bundle. A refreshed bundle contains the existing knowledge as well as the extension records; it does not discard other knowledge sources.

## Selected approach

Build a structured extension catalog from the local database copy and the server’s extension and aggregate-field rules. Resolve and validate extension facts deterministically, then let the local model phrase a concise conversational answer from those facts.

Prose-only retrieval is not sufficient for reliable lookups and comparisons. Querying a live server or character database is unnecessary for static extension definitions and would introduce an avoidable runtime dependency.

## Scope and source data

The exporter reads the active extension definitions and prerequisite relationships through the existing extension reader. It uses the custom dictionaries and aggregate-field metadata loaded by the offline content runtime.

Include:

- Localized extension name and localized description when present.
- Extension rank.
- Direct prerequisite extensions and required levels; support a requested prerequisite chain by traversing the static prerequisite graph with cycle and duplicate protection.
- For extensions with a valid aggregate target, the translated target field, measurement unit, configured display precision, aggregate formula, and server-interpreted per-level effect.
- Language-specific aliases derived from the extension names in the supported custom dictionaries.

Only active, player-visible extensions are candidates. Extensions marked inactive or hidden are excluded. Description text is cleaned of client/wiki formatting and bounded. A bonus placeholder is included only when it can be resolved from the structured effect using a verified rule; unresolved placeholder text is omitted rather than shown verbatim.

Some extensions have no aggregate target and instead unlock capabilities or alter a domain-specific rule. For those, use the localized description as the evidence. Do not present the database `bonus` value as a player-facing number unless the server code path establishes its meaning and display unit. If the description is absent or untranslated, omit it for that language.

## Effect interpretation

The `extensions.bonus` column is not uniformly a percentage. For aggregate-targeted extensions, interpret it using the field’s aggregate formula and the same normalization behavior used by the server (`ItemPropertyModifier.NormalizeExtensionBonus` and its modifier application rules):

- **Add:** report the verified additive change per level.
- **Modifier:** report the verified multiplicative change per level, using percentage wording only when the field metadata and stored value establish that representation.
- **Inverse:** report the server-normalized inverse factor, including its lower clamp where applicable; do not describe the raw database scalar as the effect.

The reported figure is the definition’s per-level contribution, not a character’s current effective value and not a prediction of a final robot, module, facility, or account statistic. The answer must identify the affected field and unit. If the effect cannot be safely projected to a translated field and unit, omit that numeric effect and retain only any valid localized description.

Keep internal extension IDs, aggregate IDs, enum names, definition keys, and untranslated dictionary keys inside the bundle. They are for linking and validation, never for player-facing answers.

## Explicit exclusions

The extension catalog must not read or export:

- Character or account extension levels, learned-extension state, or progression history.
- Player or account identities, points balances, extension-point spend, or character-derived bonuses.
- Current training status or a character-specific answer to whether an extension is available to that caller.
- EP costs, learning attributes, or other UI/database fields outside the approved facts unless separately designed and approved.
- Hidden, inactive, untranslated, or otherwise unverified extension data as if it were player-visible fact.

No live database connection is used. The bundle reflects the local database snapshot and game rules used at export time.

## Lookup and conversation behavior

Add an extension lookup domain alongside the existing item, robot, NPC, and comparison resolvers. It should use the original caller wording, interpreted English query, supported localized names, and recent bounded conversation context.

The resolver supports:

- Exact and normalized extension-name lookups in the caller’s language and English.
- Searches by a translated effect field when the question asks which extension affects that field.
- Name and effect ambiguity responses with a short list of localized candidate names.
- Follow-ups such as “what does it affect?”, “and the prerequisites?”, and “what about the next one?” when the conversation context identifies one extension or a pending choice unambiguously.
- Comparison of two named extensions. When their effects share a compatible field and unit, report the verified side-by-side per-level effects. When they affect different fields, list both effects without claiming that one is universally stronger. Ask which characteristic the player wants to compare when “better” or “stronger” has no grounded common metric.
- Explicitly bounded prerequisite answers: direct prerequisites by default; a full chain only when requested or clearly implied.

The LLM may choose natural wording and a short explanation, but may not add or alter names, ranks, prerequisite levels, formulas, numerical effects, or units. Those values come from the validated bundle. If a localized term does not resolve, stay in the caller’s language where possible and ask for the English extension name rather than guessing.

The resolver uses the existing per-source conversation context and request trace controls. It does not introduce persistent caller profiles.

## Bundle and service compatibility

- Add a typed extension section with stable internal IDs, localized views, prerequisites, and validated effect metadata.
- Advance the bundle schema and preserve loading of existing bundle schemas. Older bundles load with an empty extension catalog; the new schema requires the extension section and its validation.
- Validate uniqueness and internal references, localized display text, prerequisite levels, finite numeric values, valid aggregate formulas, and required translated labels/units before a bundle can be activated.
- Include the extension facts in existing entity/alias resolution where appropriate, while surfacing ambiguous aliases explicitly instead of silently selecting one extension.
- The bundle build stays on Main and uses its local content/database files. The generated bundle is uploaded through the existing staging/activation workflow.
- The Sparky CLI and service on the AI machine must understand the new bundle schema before the new bundle is activated. The exporter/CLI used on Main also needs the new extension builder.
- No game-server code, configuration, service, or Live server update is expected. This feature is served from the offline bundle.

## Acceptance scenarios

Implementation should support these behaviors when the local snapshot has complete translated data:

1. “What does Improved missile falloff do?” returns its localized description and verified per-level field effect without exposing an internal key.
2. “How much does each level improve it?” resolves “it” to the prior extension and reports the same verified per-level value and unit.
3. “What do I need before I can train it?” reports the direct prerequisite names and required levels, not the caller’s current learning state.
4. “Show the full prerequisite chain” returns the transitive chain without duplicates or infinite recursion.
5. “Which extension improves remote control range?” returns only extensions whose verified target/effect matches, with clarification if several candidates remain.
6. Comparing two extensions with the same compatible effect field reports their structured values. Comparing effects on different fields does not produce a universal “better” verdict.
7. Hidden/inactive extensions and extensions with missing localized names are not exposed as normal player answers.
8. A schema-6 bundle remains loadable by the updated service, and the new schema is rejected by an older service until that service is updated.
9. Extension records contain no character/account-specific state or identifiers.

## Risks and limits

- Extension descriptions may contain markup, unexpanded placeholders, or text that is incomplete relative to current server behavior. Structured effects take precedence for numeric answers; unsafe or unresolved description fragments are omitted.
- A field-level formula does not necessarily capture every domain-specific use of an extension. Untargeted effects remain description-only until their consumer code can be verified and a domain adapter is designed.
- An offline database copy may be stale relative to Live. Answers describe the built bundle and must not imply live character progression.
- Some languages may lack a translated extension name, description, field label, or unit. The affected localized answer or fact is omitted rather than replaced with an internal key or a fabricated translation.
- “Better” is contextual. An extension that improves one stat can trade off against another; the resolver must not infer a universal ranking.

## Source references reviewed

- `src/Perpetuum/Services/ExtensionService/ExtensionReader.cs` — active definitions, hidden filtering candidate, and prerequisite relations.
- `src/Perpetuum/Services/ExtensionService/ExtensionInfo.cs` — extension definition fields and database representation.
- `src/Perpetuum/Services/ExtensionService/ExtensionReaderExtensions.cs` — direct and transitive prerequisite helpers.
- `src/Perpetuum/Items/ItemPropertyModifier.cs` — aggregate-formula normalization and modifier application.
- `src/Perpetuum/AggregateFieldExtensions.cs` and `src/Perpetuum.ExportedTypes/AggregateFormula.cs` — aggregate formula/default semantics.
- `src/Perpetuum/Accounting/Characters/Character.cs` — character extension aggregation paths, reviewed to exclude character-derived values.
- `src/Perpetuum.ItemStatsExporter/SparkyRobotKnowledgeBuilder.cs` — existing extension bonus localization and aggregate stat projection pattern.
- `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeBundle.cs` — current bundle schema, validation, and structured-section conventions.
- `src/Perpetuum.ServerService2/data/customDictionary/0.json` and the other custom dictionary files — public extension labels, descriptions, aggregate labels, and localization availability.
- `docs/db_structure/database_schema_documentation.md` — `extensions`, `extensionprerequire`, and `aggregatefields` schema.
