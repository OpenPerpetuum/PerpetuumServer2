# Sparky NPC, Loot, and Item-Origin Knowledge Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Extend Sparky's offline bundle with verified NPC stats, loot, configured spawn regions, and static item acquisition origins, while fixing existing robot bonus and slot-count routing.

**Architecture:** Build localized, validated structured records from the local database snapshot and the server's entity, loot, and configuration rules. Add deterministic NPC, acquisition, and comparison resolvers; let the existing model phrase answers from those facts while retaining the current API and delivery contract.

**Tech Stack:** .NET 8, C#, Autofac `OfflineContentRuntime`, server entity and loot services, custom dictionaries, JSON knowledge bundles, Sparky Dev profile and replay panel.

**Spec:** `docs/superpowers/specs/2026-10-15-sparky-npc-loot-item-origins-design.md`

## Global Constraints

- Export only from the configured local database snapshot; never connect to Live database.
- Construct NPC stats using the server entity factory and initialized properties; omit runtime-dependent or unlocalized facts.
- Preserve NPC-specific and flock-wide loot profiles separately; report configured ranges and probabilities as possible drops, not expected yield.
- Treat spawn locations as configured regions from the snapshot, not current population or exact live positions.
- Keep account, character, caller, and player-owned state out of the bundle.
- Do not claim source completeness or item unobtainability from absence in the initial catalog; do not report current market availability.
- Preserve the existing 2,000-character reply cap and HTTPS API contract.
- Publish/update both the ItemStatsExporter CLI and Sparky service on AI before activating a bundle with the new schema. Do not update Main or Live game-server binaries/configuration for this scope.
- Do not add or run automated tests in this implementation unless the user separately asks for testing; validate with the existing exporter, bundle validator, build, and manual Dev-profile replay workflow.

## Review Focus

1. An NPC property depends on zone/runtime state: omit it rather than exporting an initialized default as a real stat. Validate with the NPC stat question in Task 3.
2. The same NPC definition appears in different flocks or regions: retain separate effective loot profiles instead of merging them. Validate with the loot question in Task 4.
3. Loot quantity and probability are misread as guaranteed or expected yield: preserve configured ranges and probability labels. Validate both a known loot entry and reverse ranking in Task 4.
4. A language lacks a display translation: omit only the affected localized fact and never show a raw key. Validate at least one translated language in Task 2 and Task 5.
5. A name or tier alias resolves to multiple NPC/item definitions, or a follow-up has an unclear referent: ask a clarification instead of selecting by rank. Validate in Task 6.

---

### Task 1: Route existing robot bonuses and component slot counts

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyRobotIntentResolver.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyRobotLookup.cs`

**Interfaces:**
- Consumes: `SparkyRobotRecord`, `SparkyLocalizedRobotComponentView.SlotCount`, and `SparkyRobotQuestionFocus` from `SparkyRobotKnowledge.cs`.
- Produces: Existing `StructuredRobot` routing for bonus and component-slot questions; no bundle schema changes.

- [ ] Inspect the graph impact notes for the three routing files before editing these shared, high-traffic classes; record the direct callers and consumers in the change summary.
- [ ] Extend deterministic cue correction so “robot/chassis/extension bonus” resolves to the existing bonus facts and “how many leg/head/chassis slots” resolves to the matching component's existing slot count.
- [ ] Keep the generated interpreter's intent/focus proposal subordinate to the verified correction and the resolved robot identity; do not invent new robot facts.
- [ ] Build the exporter and manually replay “What bonuses does Castel have?” and “How many leg slots does Castel have?” against the current Dev bundle. Confirm the answer names the relevant component and reports its stored slot count.

### Task 2: Add NPC and acquisition bundle records

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcKnowledge.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeBundle.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyBundleCatalog.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/Program.cs`

**Interfaces:**
- Produces `SparkyNpcRecord`: internal definition name, localized NPC views, and zero or more distinct loot profiles.
- Produces `SparkyLocalizedNpcView`: localized display name and recognized `AnswerStat` values.
- Produces `SparkyNpcLootTable` records once per NPC or flock, with table IDs referenced from effective loot profiles; item labels are resolved from the selected bundle dictionary at answer time.
- Produces `SparkyNpcLootProfile`: profile identity, optional NPC/flock loot-table IDs, and applicable configured regions.
- Produces `SparkyAcquisitionSource`: non-NPC source kind, translation keys for source/location/requirements, and shared item/quantity entries. NPC/flock origins are read from the shared loot tables to avoid duplicate loot records.
- Adds non-null `Npcs`, `NpcLootTables`, `NpcLootProfiles`, and `AcquisitionSources` bundle sections; schema 6 requires them, while schemas 1 through 5 deserialize missing sections as empty and remain loadable for rollback.

- [ ] Define key-based shared records so labels may be omitted per language without removing valid facts from other languages; keep database IDs and definition names internal to resolvers.
- [ ] Add the NPC, shared loot-table, loot-profile, and acquisition sections to `SparkyKnowledgeBundle` and include NPC names in alias-index construction without changing existing item/robot ambiguity behavior.
- [ ] Validate unique definitions/source IDs, localized-language coverage, finite numeric stats, nonnegative loot ranges, `min <= max`, and the exact probability range accepted by `LootGenerator`; validate each present display label before accepting schema 6.
- [ ] Include NPC/acquisition data in `ComputeGameContentRevision` and bundle version seeding so changes to those records produce a different bundle version.
- [ ] Verify the validator still accepts schema versions 1 through 5 and requires the new sections for schema 6; use the normal `--validate-bundle` CLI on an exported schema-6 bundle before any activation.

### Task 3: Export server-calculated NPC stats

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcKnowledgeBuilder.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/Program.cs`
- Reference: `src/Perpetuum.ItemStatsExporter/SparkyRobotKnowledgeBuilder.cs`
- Reference: `src/Perpetuum.ItemStatsExporter/Program.cs` (`LoadAggregateMetadata` and offline bundle construction)

**Interfaces:**
- Consumes: `IEntityDefaultReader`, `SparkyDictionaryCatalog`, aggregate-field metadata, and `SparkyEntityTierMetadata`.
- Produces: `SparkyNpcKnowledgeExport Build(IEntityDefaultReader defaults, SparkyDictionaryCatalog dictionaries, IReadOnlyDictionary<int, AggregateFieldMetadata> metadata)`.

- [ ] Select translated NPC definitions using the server's NPC category flags and the same canonical dictionary-name rule as the robot builder.
- [ ] Create each NPC with `Entity.Factory.CreateWithRandomEID`, initialize it without adding it to a zone, and read only aggregate fields whose metadata and requested-language labels are valid.
- [ ] Reuse the existing stat metadata and formatting pipeline for units, precision, multiplier, and offset; omit a field when its value cannot be calculated safely without runtime zone state.
- [ ] Emit per-NPC diagnostics for construction/initialization failures and missing metadata, then attach the export and diagnostics in `BuildKnowledgeBundle`.
- [ ] Build the bundle from the local snapshot and manually inspect a known NPC stat record in English plus one non-English localized view; confirm no internal property key appears as player text.

### Task 4: Export effective NPC/flock loot and configured spawn regions

**Files:**
- Modify: `src/Perpetuum.Bootstrapper/OfflineContentRuntime.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcLootBuilder.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcSpawnMapBuilder.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/Program.cs`
- Reference: `src/Perpetuum/Services/Looting/ILootService.cs`
- Reference: `src/Perpetuum/Services/Looting/LootService.cs`
- Reference: `src/Perpetuum/Zones/NpcSystem/Flocks/Flock.cs`
- Reference: `src/Perpetuum/Zones/NpcSystem/Presences/PresenceConfigurationReader.cs`
- Reference: `src/Perpetuum/Zones/NpcSystem/Presences/InterzonePresences/InterzonePresenceConfigReader.cs`

**Interfaces:**
- Consumes: the local offline runtime's initialized `ILootService`, translated entity defaults, and the direct/interzone presence configuration readers.
- Produces: `IReadOnlyList<SparkyNpcSpawnProfile> SparkyNpcSpawnMapBuilder.Build(IPresenceConfigurationReader directReader, IInterzonePresenceConfigurationReader interzoneReader, IReadOnlyList<int> enabledZoneIds, IReadOnlyList<SparkyNpcFlockConfiguration> flocks)` and `SparkyNpcLootExport SparkyNpcLootBuilder.Build(ILootService loot, IEntityDefaultReader defaults, SparkyDictionaryCatalog dictionaries, IReadOnlyList<SparkyNpcSpawnProfile> spawnProfiles)`.

- [ ] Register `LootService`, `PresenceConfigurationReader`, and `InterzonePresenceConfigReader` only in `OfflineContentRuntime`, using the same `OnActivated(e => e.Instance.Init())` registration behavior for `LootService` as `PerpetuumBootstrapper`; do not add zone startup, listeners, or background services to the offline runtime.
- [ ] Build the static spawn map by reading enabled zone IDs from the local snapshot, parsing direct and interzone presences with the existing readers, and mapping `npcflock` presence/definition rows into `SparkyNpcFlockConfiguration` values.
- [ ] For each translated NPC, collect `ILootService.GetNpcLootInfos(definition)` and `GetFlockLootInfos(flockId)` as separate entries inside each effective profile, matching `Flock.CreateMemberInZone` composition without rolling a random drop; create an NPC-only profile when no configured flock profile exists.
- [ ] Preserve min/max quantity, configured probability, item translation, and NPC/flock provenance. Do not merge profiles that differ by flock or region; leave region empty when the static configuration cannot resolve it.
- [ ] Manually inspect a known NPC with both NPC-specific and flock loot, one interzone spawn, and one unresolved/dynamic spawn; verify results describe possible configured drops and never claim exact live population or expected yield.

### Task 5: Build static item acquisition sources

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyItemAcquisitionBuilder.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/Program.cs`
- Reference: `src/Perpetuum/Services/MissionEngine/Missions/MissionObjects.cs`
- Reference: `src/Perpetuum/Services/MissionEngine/MissionDataCacheObjects/MissionDataCache.cs`
- Reference: `src/Perpetuum/Zones/Artifacts/Repositories/ArtifactReader.cs`
- Reference: `src/Perpetuum/Zones/Artifacts/Generators/Loot/ArtifactLootGenerator.cs`
- Reference: `src/Perpetuum/Services/Relics/RelicLoot.cs`
- Reference: `src/Perpetuum/Zones/Intrusion/Outpost.cs`
- Reference: `src/Perpetuum/Services/ItemShop/ItemShop.cs`
- Reference: `src/Perpetuum/Services/ItemShop/ItemShopEntry.cs`
- Reference: `src/Perpetuum/Zones/Training/Reward/TrainingRewardRepository.cs`
- Reference: `docs/db_structure/database_schema_documentation.md`

**Interfaces:**
- Consumes: the Task 4 NPC loot export and server-configured mission, artifact, relic, SAP, training, and item-shop content from the local snapshot.
- Produces: one compact acquisition-source record per configured path with translation keys and item definition keys; the resolver builds localized answer facts for the requested language.

- [ ] Reuse existing server readers/conversion logic for each source. Where a source is represented only by static configuration rows, keep the query bounded to documented columns and apply the source's server-side interpretation before exporting.
- [ ] Add sources for mission item rewards, artifact and relic loot tables, intrusion SAP loot with its stability range, training rewards, and item-shop offers/locations.
- [ ] Reuse Task 4's effective NPC loot profiles to add NPC and flock loot origins; do not make separate, inconsistent interpretations of NPC drops.
- [ ] Exclude current market data, purchase counts, global-limit availability, and season-dependent package redemption. Keep static item-shop price/standing requirements only when the server configuration defines them.
- [ ] Omit only the untranslated source/item label for the affected language; distinguish an empty indexed result from unsupported or unindexed acquisition sources.
- [ ] Manually inspect origins for opal shards and Universal Tokens plus one item with mission or SAP sources; confirm no market-availability claim is generated.

### Task 6: Add deterministic NPC, loot, comparison, and origin routes

**Files:**
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcIntentResolver.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcLookup.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyNpcComparisonResolver.cs`
- Create: `src/Perpetuum.ItemStatsExporter/SparkyItemOriginResolver.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyQuestionInterpreter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyScopePolicy.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyComparisonCoordinator.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyConversationUpdateFactory.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs` to include the new route/focus in existing trace diagnostics.
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyRobotIntentResolver.cs` only for the Task 1 cue corrections.

**Interfaces:**
- Consumes: schema-6 `Npcs` and `AcquisitionSources`, original caller wording, interpreted English query, bounded conversation context, and localized views.
- Produces: deterministic `SparkyNpcAnswerFacts`, `SparkyNpcComparisonResolver` implementing `ISparkyComparisonDomainResolver` with `Domain == "Npc"`, and localized item-origin/reverse-loot answer facts for `SparkyAnswerRouter`.

- [ ] Add `StructuredNpc` with NPC focuses for stats, loot, spawn regions, and comparison; add item focuses for acquisition origins and reverse NPC-loot lookup while leaving ordinary item stat/recipe routing intact. Update the interpreter's JSON contract, scope policy, and trace focus fields for the new intent/focus values.
- [ ] Resolve NPCs through localized aliases and item references through the existing tier/name resolver; use recent context only for an unambiguous omitted subject, otherwise ask a clarification.
- [ ] Implement “which NPC drops X?” with at most five unique NPCs and bounded distinct profile variants under each, and “which drops the most X?” with at most three unique NPCs ranked by the highest configured maximum quantity among individual matching entries; show quantity range and probability, do not sum independent entries or label the ranking expected yield.
- [ ] Implement NPC comparison through `SparkyComparisonCoordinator`; compare shared recognized fields or request a criterion for “stronger” when no safe universal score exists.
- [ ] Format validated facts for the answer composer as exact required strings. The model may provide connective prose but may not add numeric stats, quantities, probabilities, regions, source types, or ranking claims.
- [ ] Manually replay all seven spec acceptance scenarios on the AI service's Dev profile, including one ambiguous alias and one follow-up; confirm traces identify the selected structured route/focus and source profile.

### Task 7: Document export and Dev-to-Live deployment boundary

**Files:**
- Modify: `src/Perpetuum.ItemStatsExporter/README.md`
- Reference: `tools/Refresh-SparkyKnowledge.ps1`
- Reference: `docs/superpowers/specs/2026-10-15-sparky-npc-loot-item-origins-design.md`

- [ ] Document required local snapshot inputs, source coverage, stale-snapshot limits, omitted/untranslated facts, and the distinction between configured loot ranking and expected yield.
- [ ] Document the established sequence: publish CLI and service, back up and update both AI installations, restart AI service, export from the local snapshot, validate and stage the bundle, activate on Dev, then replay and inspect before any explicit Live promotion.
- [ ] Build the affected .NET solution with `dotnet build PerpetuumServer2.sln -c Release`, then validate the generated bundle using the documented CLI command:

```powershell
$bundlePath = 'E:\MyStuff\Projects\PerpetuumServer2\sparky-knowledge.bundle.json'
dotnet run --project src/Perpetuum.ItemStatsExporter -c Release -- --validate-bundle $bundlePath
```
- [ ] Confirm `/health` reports the activated bundle on AI and the existing API remains unchanged. Confirm no Main/Live game-server package or configuration change is part of this rollout.

## Implementation rulings

- Ruling: Store loot tables once and keep acquisition/source labels as translation keys resolved at answer time — the first full export repeated localized rows across all profiles and produced a 436,814,313-byte bundle; de-duplication preserved separate NPC/flock provenance and reduced it to 147,427,898 bytes. Cost if wrong: a broken table reference or missing dictionary key could suppress a fact, so the schema validator checks references and requires a translation in at least one supported language.
- Ruling: Raise the bounded bundle request/catalog limit from 100 MiB to 256 MiB — the valid de-duplicated snapshot is 140.60 MiB and would otherwise be rejected by the existing Admin Panel upload cap. Cost if wrong: upload/validation temporarily uses more disk and memory; the limit remains finite and the admin listener stays loopback-only behind its existing tunnel/authentication.
- Ruling: Reverse item-to-NPC answers count unique NPC definitions toward the five/three-result caps, while listing up to two distinct loot variants and four region labels per variant. Equivalent quantity/chance/source variants merge their configured regions; distinct variants remain separate, and the answer marks omitted variants/regions. This prevents one NPC configured in many flocks from hiding other NPCs or overwhelming the compact reply.

## Deployment Impact

The implementation changes the offline exporter and the AI-hosted Sparky service because they must build/read the new bundle schema and routes. Publish and update both the command-line exporter and service on AI, then create and activate a new bundle on Dev. The HTTPS answer API stays unchanged, so Main and Live server binaries/settings do not need an update. Live knowledge remains read-only until the user explicitly promotes a reviewed Dev revision.
