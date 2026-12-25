# Sparky NPC, Loot, and Item-Origin Knowledge

**Status:** Approved by user on 2026-10-15
**Design direction approved:** 2026-10-15

## Goal

Extend Sparky's offline, versioned knowledge bundle so ordinary players can ask grounded questions about NPC stats and loot, compare NPCs, find which NPCs drop an item, and learn other configured ways to obtain an item. Also correct structured routing for existing robot bonuses and component slot counts, which are already present in the robot bundle but are not consistently reached by natural questions.

The exporter must use the local database copy and the server's entity/property/loot rules. It must not connect to the Live database or require the Live game server to answer these static questions. Market listings and current market availability are outside this scope.

## Approaches considered

1. **Add prose-only retrieval passages.** This is the smallest change, but it cannot reliably rank NPCs by loot quantity, combine NPC and flock loot, or compare numeric stats.
2. **Add structured offline catalogs and domain resolvers (selected).** The exporter builds localized NPC, loot, spawn-configuration, and item-origin facts from the local snapshot. Deterministic resolvers select and verify facts; the LLM composes a concise, conversational answer from those facts.
3. **Query the game server for facts on demand.** This could reflect runtime state but adds a request path, security and availability dependencies, and possible game-server load. It is unnecessary for the static facts in this scope.

## Data and export design

### NPC facts

- Export recognized NPC stats by constructing the NPC entity through the existing server factory and reading its initialized property dictionary, using the same aggregate-field metadata and custom-dictionary translation rules as existing item and robot exports.
- `OfflineContentRuntime` deliberately omits full game-server startup and zone simulation. Extend it only with the repository/service registrations needed for offline content reads; do not start zones, listeners, or background processes. Reuse the server's `ILootService` initialization and the presence configuration readers (or an exporter projection that follows their parsing rules) for static facts.
- Include only facts with supported aggregate metadata and a human-readable translation in the requested language. Do not expose definition names, aggregate enum names, or untranslated internal keys in answers.
- Do not invent a default stat when entity construction or calculation fails. Record a diagnostic and omit only the unsupported NPC or fact as appropriate.
- NPC comparison uses the existing shared comparison coordinator through an NPC resolver. A request for a named metric returns only a validated comparable field. A broad comparison may list shared recognized stats that differ. Adjectives such as “stronger” do not imply a universal score; if the intended metric cannot be inferred safely, Sparky asks which characteristics to compare.

### NPC loot and configured spawn regions

- Preserve the server's actual loot composition: `npcloot` entries attach to an NPC definition, while `npcflockloot` entries attach to a flock. `Flock.CreateMemberInZone` combines both generators for each NPC.
- Export loot item, minimum and maximum quantity, configured probability, and whether each entry is NPC-specific or flock-wide. Group entries into effective profiles for one NPC/flock/region configuration, matching the two generators composed by the server. An unspawned NPC can still have an NPC-only profile. Answers describe possible configured drops, not guaranteed drops.
- Associate a configured NPC loot profile with its flock, presence, spawn set, and enabled zone(s) where these relationships can be resolved. Include all zones for inter-zone configurations where the source data explicitly maps them.
- Treat this as the configured spawn map from the database snapshot, not a claim about current NPC population or exact live positions. A loot-table NPC without a statically resolved spawn is still eligible for a loot answer, but Sparky must say that no configured region was found rather than guess one.
- Dynamic, mission-triggered, reinforcement, or other temporary spawns are not presented as fixed regional spawns unless their configuration resolves to a static region through the same verified path.

### Reverse loot lookup and ranking

- Build an item-to-NPC index over each NPC's effective configured loot profile, including both NPC-specific and flock-wide entries. Keep separate profiles where an NPC's loot differs by flock or region.
- “Which NPC drops X?” returns a short list of up to five unique NPCs, showing relevant configured loot-profile variants and known spawn regions beneath each NPC. A multi-flock NPC must not consume multiple result slots or hide other NPCs.
- “Which NPC drops the most X?” returns up to three unique NPCs ranked by the highest configured maximum quantity among matching individual entries in any effective loot profile for that NPC. Display the quantity range and configured probability beside each relevant profile variant. Do not sum independently rolled entries or present the ranking as expected yield or drop frequency.
- If multiple matching profiles differ, show up to two relevant variants and four region labels per variant under the NPC, and mark when additional variants or regions were omitted from the summary. Do not combine mutually distinct flock profiles into a fictional single profile.

### Item-origin catalog

Build an extensible reverse index from item definitions to verified, configured acquisition sources. NPC and flock loot entries come from the effective NPC loot profiles above; the initial additional sources are:

- NPC-specific and flock-wide loot, with configured spawn regions when available;
- configured mission item rewards, including translated mission names when the dictionary supplies them;
- artifact and relic loot tables, labelled by their configured artifact or relic type;
- outpost SAP loot, including the configured site/SAP and stability range;
- training rewards;
- configured item-shop offers and locations.

The item-shop catalog reports configured offers, location, item quantity, and static price/standing requirements where available. It does not claim current availability: `purchasecount` and global limits can change at runtime and are not represented as live stock.

Sparky reports the configured sources found in the exported catalog, and distinguishes an empty result from an unsupported/unindexed source. It must not claim an item is unobtainable merely because none of the indexed sources contains it. Seasonal package contents and other sources with redemption or season-dependent availability can be added through the same source model later; they are not treated as currently available static sources in this slice.

Market orders and current market availability remain excluded. If asked about them, Sparky should state that the local catalog does not contain live market data.

### Localization and safety

- Preserve localized output for the languages present in the supported custom dictionary catalog, using dictionary `0.json` as the source of truth for available translation keys. Store reusable loot/acquisition facts once with dictionary keys and resolve labels at answer time instead of duplicating each row for every language.
- Share NPC-specific and flock-wide loot tables by table ID across effective spawn profiles; profiles keep their own NPC/flock references and configured regions so provenance and regional differences remain intact.
- Keep static database definitions and source identifiers internal to the bundle. Do not include account, character, caller, or player-owned state.
- If a required display label is absent from that language's dictionary, omit that label-dependent fact rather than emitting an internal key or fabricated translation.
- The response remains within the existing 2,000-character platform limit for both Discord and in-game delivery.

## Routing and conversation behavior

- Add a structured NPC route with focuses for stats, loot, configured spawn regions, and comparisons. Add item-origin and reverse item-to-NPC lookup focuses to the existing structured item/knowledge routing boundary.
- Route corrections use the caller's original wording, interpreted English query, existing item tier/name resolution for item references, localized NPC aliases for NPC references, and recent bounded conversation context. A follow-up such as “What does it drop?” may reuse a recently resolved NPC; a follow-up such as “and where can I get that?” may reuse a recently resolved item only when the context makes the reference unambiguous.
- Correct robot question routing for extension bonuses and component slot counts using existing verified robot facts, including singular “leg slot” wording. Do not fabricate new robot facts for this routing fix.
- The LLM may phrase the response naturally but may not supply or alter numeric stats, quantities, probabilities, rankings, source names, or comparison results. These must come from validated catalog facts. If facts are incomplete or ambiguous, ask a clarification or state the limit of the local records.
- Keep this work compatible with the existing persona, per-source conversation context, trace/content-capture controls, profile tuning, and source-only reply behavior.

## Bundle and service compatibility

- Add versioned structured records to the knowledge bundle and validate localized views, numeric values, source references, quantity ranges, and probability ranges before activation.
- Advance the bundle schema while continuing to load schema versions 1 through 5 for rollback; schema-6 bundles must contain the new NPC and acquisition sections, while missing sections in older bundles default to empty.
- Continue using the existing offline exporter invocation and staged bundle activation flow. Refreshing game content means exporting from the local database copy and activating the resulting bundle on the AI machine.
- The expanded bundle may be larger than 100 MiB. Keep the Admin Panel upload cap bounded at 256 MiB and validate the complete uploaded bundle before it enters the catalog.
- Because the AI service must understand the new bundle schema and answer routes, publish and update both the ItemStatsExporter CLI and Sparky service on the AI machine before activating the new bundle.
- Keep the existing HTTPS API request/response contract unchanged. No Main or Live game-server code, configuration, or service update is required for this scope. A future dynamic-data path would require a separate design and explicit game-server change assessment.

## Acceptance scenarios

The implementation must support these intents when the local snapshot contains the required facts:

1. “What does Nuimqol Grand Observer drop?” — list possible NPC-specific and flock-wide loot with ranges and chances.
2. “What are Thelodica Superior Observer stats?” — list all recognized, translated stats available from the initialized NPC entity.
3. “Is Pelistal Superior Observer stronger than Pelistal Grand Observer?” — compare supported shared fields or ask which characteristics; do not produce an unsupported overall verdict.
4. “Where do I get opal shards?” and “Where do I get Universal Tokens?” — list configured, indexed static origins and explicitly exclude live market availability.
5. “Which NPC drops industrial kernels?” — return up to five unique matching NPCs with distinct configured profile variants and regions where known.
6. “Which NPC drops more common kernels?” — return up to three unique NPCs ranked by the highest configured maximum quantity in any individual matching entry, displaying the corresponding range and chance.
7. Robot follow-ups asking for chassis/extension bonuses or leg slots — use the existing robot bundle facts despite natural wording variations.

Manual validation should use the AI service's Dev profile and replay/request tooling. No automatic promotion to Live is part of this work.

## Risks and limits

- An offline database copy can be stale; answers describe that export's configured records, not an assertion that Live has identical content.
- Flock loot varies by flock and can vary by zone. The exporter and resolver must preserve that grouping.
- Loot probability and quantity describe independent configured entries; the ranking must not be described as expected yield.
- Some mission, relic, artifact, and item-shop labels may lack dictionary translations. Those facts may be omitted for a language under the existing translation rule.
- A static source index is not proof of exhaustive acquisition paths. The answer must not claim “only source” or “unobtainable” from absence in the initial catalog.
- The NPC entity construction path may not calculate every runtime-dependent field outside a zone. Such fields must be omitted unless a safe offline calculation path is verified.

## Source references reviewed

- `src/Perpetuum/Services/Looting/LootService.cs` — NPC, flock, and intrusion loot readers.
- `src/Perpetuum/Zones/NpcSystem/Flocks/Flock.cs` — combines per-NPC and flock-level loot when spawning an NPC.
- `src/Perpetuum/Zones/NpcSystem/Presences/PresenceConfigurationReader.cs` and `src/Perpetuum/Zones/NpcSystem/Presences/InterzonePresences/InterzonePresenceConfigReader.cs` — presence-to-zone configuration paths.
- `src/Perpetuum/Services/MissionEngine/Missions/MissionObjects.cs` and `src/Perpetuum/Services/MissionEngine/MissionDataCacheObjects/MissionDataCache.cs` — configured mission rewards.
- `src/Perpetuum/Zones/Artifacts/Repositories/ArtifactReader.cs` and `src/Perpetuum/Zones/Artifacts/Generators/Loot/ArtifactLootGenerator.cs` — artifact loot.
- `src/Perpetuum/Services/Relics/RelicLoot.cs` — relic loot tables.
- `src/Perpetuum/Zones/Training/Reward/TrainingRewardRepository.cs` — configured training rewards.
- `src/Perpetuum/Zones/Intrusion/Outpost.cs` and `src/Perpetuum/Services/Looting/LootService.cs` — SAP loot.
- `src/Perpetuum/Services/ItemShop/ItemShop.cs` and `src/Perpetuum/Services/ItemShop/ItemShopEntry.cs` — configured shop offers and runtime purchase counts.
- `docs/db_structure/database_schema_documentation.md` — relevant table columns and relationships.
- `src/Perpetuum.ItemStatsExporter/SparkyRobotKnowledgeBuilder.cs`, `SparkyComparisonCoordinator.cs`, and `SparkyAnswerRouter.cs` — existing offline entity calculation, comparison, and route patterns.
