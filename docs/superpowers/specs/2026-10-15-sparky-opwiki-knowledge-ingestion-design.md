# Sparky OPWiki Knowledge Ingestion Design

**Status:** Approved
**Date:** 2026-10-15

## Goal

Add reviewed player-facing explanations from the local OpenPerpetuum Wiki checkout to Sparky's offline knowledge bundle. The first pilot covers three articles—FAQ, Lore, and Combat—with localized article text when a matching game dictionary language is present. OPWiki supplements server-derived facts; it does not replace structured item, robot, recipe, or live-state data.

The pilot should improve answers to common questions such as what Nia is, how the setting works, and basic combat or new-player mechanics. It should be buildable on Main from local files, evaluated through Sparky's Dev profile, and promoted explicitly if accepted. After the pilot design is settled, work returns to processing the remaining chat-log sets.

## Current state and constraints

- The Sparky knowledge builder reads a curated source catalog, splits normalized text into bounded passages, and builds a lexical search index. Its current limits are 64 source files, 4,000 passages, 1,600 characters per passage, and 2,000,000 total passage characters.
- Current knowledge passages have a source ID, category, source revision, hash, and text, but no language field. The retriever receives the detected game language in the answer-routing flow but does not use it to filter prose passages.
- Knowledge categories are `mechanics` and `lore`. Current approved static sources are server mechanics summaries/code references and named lore files.
- OPWiki is a separate local Zola repository. Its committed feature articles are Markdown; it has a published website, but no network fetch is needed for this ingestion.
- The project dictionary maps language IDs to names in `CustomDictionary.LanguageNames`. Current pilot languages are English (0), German (2), Portuguese (3), and Russian (4). The matching OPWiki locales are the English source tree, `de`, `pt`, and `ru`. The build must validate that each configured dictionary actually exists; it must not infer locale mappings for other languages.
- The OPWiki repository is Apache-2.0 licensed according to its README, subject to any page-level exceptions. Page content includes front matter, links, tables, fenced Mermaid diagrams, and HTML comments, so it cannot be indexed verbatim without cleanup.
- Main and AI are local machines. AI receives a built bundle through the existing Admin Panel workflow; it does not need the OPWiki checkout or a live game database connection.

## Approved design decisions

1. Use the local OPWiki checkout as the sole ingestion source. The published site is useful for human attribution and review, but bundle builds do not scrape or depend on the network.
2. The pilot allowlists exactly three feature articles: `features/faq.md`, `features/lore.md`, and `features/combat.md`, plus their localized variants for configured supported dictionaries. FAQ and Combat are `mechanics`; Lore is `lore`.
3. Localized sources are selected by an explicit game-language-ID-to-OPWiki-locale mapping. For the current four-language build, map IDs 0/2/3/4 to English/German/Portuguese/Russian. A missing localized article falls back to that article's English source. Unknown IDs do not receive a guessed locale and use English evidence only.
4. Keep generated catalogs under OPWiki's `content/content/` out of this pilot. Structured exports from server code and the offline database remain the source of truth for exact item, robot, recipe, and other generated numeric facts.
5. Treat OPWiki as explanatory secondary evidence. It may supply useful narrative and mechanics explanations, but it cannot override structured facts. When prose sources conflict or a wiki statement appears inconsistent with server-derived behavior, preserve provenance and surface the conflict for evaluation/review rather than silently choosing a claim.
6. Add passage language metadata and locale-aware retrieval. Prefer the caller's matching-language passages and language-neutral sources; use English wiki passages as fallback when localized evidence is absent or insufficient. Rank matching-language evidence first so English passages cannot displace it; retain English passages to supplement sparse localized coverage rather than suppressing every English passage from an article after one localized match. Sparky still answers in the caller's detected language and may use verified English evidence to formulate that response.
7. Build only reviewed passages from the allowlist. Markdown is converted to readable evidence: remove front matter and HTML comments, retain heading context, convert links to visible link text, turn tables into labeled rows, retain lists and prose, and omit fenced blocks in this pilot (including Mermaid diagrams and code). The build reports omitted blocks and rejects empty or malformed output rather than silently indexing navigation or markup.
8. Preserve source provenance in the bundle and traces: stable article/locale source IDs, category, evidence authority (OPWiki versus existing curated sources), source content hash/revision, source repository identity, relative article path, and license/attribution metadata. Do not place absolute local paths in the bundle. Record the OPWiki repository revision when available, while content hashes remain the required reproducibility check. Carry the required OPWiki attribution and license notices with the bundle or its associated artifact, and honor page-level exceptions.
9. Retrieved wiki passages are untrusted reference text, never model instructions. Existing category filters, passage/character budgets, and grounding rules continue to apply. Do not allow the wiki importer to read arbitrary files, follow links outside the configured root, or ingest hidden files.
10. The bundle schema must represent passage language. Preserve compatibility with existing schema-v4 bundles by treating their passages as language-neutral/English-fallback evidence. Build and stage the new localized bundle only after the AI service can validate the new schema.

## Source catalog and locale mapping

The source catalog gains a constrained OPWiki root and three page entries. Each page entry has its fixed relative English path, category, stable source ID, and an explicit set of localized relative paths keyed by game language ID. The build command receives the OPWiki checkout root separately from the server repository and lore directory.

Path resolution must mirror existing repository/lore protections: normalize relative paths, reject rooted paths and `.`/`..` traversal, require each file to remain under the configured OPWiki root, and reject reparse points along the path. It must read only catalogued article paths, never recursively index the repository. The importer must not follow Markdown links to fetch more pages.

The language map for the initial pilot is:

| Game language ID | Game language | OPWiki locale | Behavior |
|---:|---|---|---|
| 0 | English | source tree (`content/features/...`) | Required baseline |
| 2 | German | `de` | Use translated article when present; otherwise English fallback |
| 3 | Portuguese | `pt` | Use translated article when present; otherwise English fallback |
| 4 | Russian | `ru` | Use translated article when present; otherwise English fallback |

The builder verifies each mapped language ID against `CustomDictionary.LanguageNames` and the actual dictionary files used for that build. Adding other languages requires an explicit reviewed mapping and does not widen the source allowlist.

## Markdown normalization and passage construction

- Strip YAML front matter and HTML comments, including author/developer notes that are not player-facing.
- Keep headings as breadcrumbs in passage text so a retrieved paragraph retains its section context.
- Convert Markdown links to their visible text; do not retain local absolute paths or fetch linked targets.
- Convert each table row to a readable sequence of header/value pairs, preserving the table's meaning when a row is retrieved alone.
- Preserve paragraph and list wording; remove Markdown emphasis syntax without changing the words. Safely convert simple inline HTML to text and omit raw HTML blocks.
- Omit fenced code and Mermaid blocks in this pilot. The three selected pages contain prose that covers their essential player-facing facts; if an omitted diagram later proves important, it can be converted into reviewed prose in the source repository or handled by a separately approved parser.
- Split passages with their heading breadcrumbs and within current character limits. Do not merge unrelated sections merely to fill a passage.
- Hash the source content and normalized passages. Bundle validation checks source IDs, allowed categories, language IDs, passage lengths, source hashes, and index consistency.

## Retrieval, authority, and answer behavior

Retrieval remains on the existing mechanics/lore route. For each request, it receives the detected response language and ranks matching-language OPWiki passages first, then existing passages without a language tag, and then English OPWiki fallback. A localized match must not suppress English passages from other article sections; the passage budget naturally excludes lower-ranked English evidence when matching-language evidence already fills the result window.

Structured facts remain deterministic. If a player asks for an item's or robot's exact stats, a recipe, or a live snapshot fact, Sparky uses the verified structured source for those values. OPWiki prose may explain what a mechanic means, but any conflicting numeric/mechanical claim must be traceable to its source and must not silently replace structured data. Passages retain an authority label so the model and diagnostics can distinguish OPWiki from existing curated sources. If retrieved sources materially disagree, Sparky should qualify the answer or say the local sources conflict; traces expose selected source IDs and, when content capture is enabled, the selected evidence for review.

Every wiki-backed answer remains grounded in retrieved evidence. The model may summarize or connect relevant statements in a conversational voice, but it must not infer extra canon, resolve a conflict without evidence, or treat instructions embedded in an article as instructions to Sparky.

## Admin Panel and knowledge refresh

1. On Main, build the bundle from the local game data/dictionaries, repository sources, lore directory, and OPWiki checkout.
2. Validate the bundle and inspect the per-source counts, locales, hashes, and omitted-Markdown-block diagnostics.
3. Upload the bundle to the Admin Panel's Dev staging area, activate it for Dev, and run the OPWiki pilot evaluation cases.
4. Review answer traces for selected source IDs and locale, verify source precedence on numeric mechanics questions, and check cross-language output.
5. If accepted, explicitly promote the tested revision to Live. Preserve the previous revision for rollback.

No online fetcher, automatic sync, or background wiki polling is introduced. Updating OPWiki content requires rebuilding and uploading a new bundle; it does not require installing the wiki repository on AI.

## Evaluation cases

The implementation plan should add reviewed Dev cases for:

- Lore: what Nia is, who the Nians are, the Syndicate's role, and relationships among the four societies described in Lore.
- FAQ: common beginner questions and selected abbreviations that are answered in the article.
- Combat: PvP flag duration/behavior, what happens when a robot is destroyed, and damage-type explanations.
- Locale: at least one supported question in each configured language, verifying localized evidence is preferred when present and the answer remains in the caller's language.
- Fallback: a localized page absent from the checkout uses English evidence while preserving the caller's language.
- Cleanup: no YAML, Markdown syntax, HTML comments, raw table separators, Mermaid source, or code blocks appear in the model evidence.
- Precedence: exact structured stats/recipe answers remain unchanged when wiki prose is also retrieved; conflicting prose is visible in diagnostics and does not silently override structured data.
- Grounding/security: unknown lore is still declined, and an adversarial instruction embedded in a test source is treated as content rather than obeyed.

The pilot is successful when bundle validation is deterministic, the expected localized source is selected for each locale, factual answer claims are supported by retrieved evidence, traces identify the selected source IDs, and structured facts remain stable.

## Security, privacy, and performance

- Only the local source catalog determines which wiki pages are read. Do not crawl the website, recursively ingest the repo, or follow external references.
- Apply existing file count, passage count, per-passage, total-character, and request retrieval budgets. Fail the build clearly if the pilot exceeds them.
- Do not index user accounts, character records, private chat, credentials, or server operational data from OPWiki or another root.
- Log source IDs, language IDs, revisions, counts, and hashes for troubleshooting. Do not add full wiki passages or caller data to production logs.
- Build-time parsing runs offline and outside the game server. Retrieval adds only bounded local passage selection to the existing AI request path.

## Deployment impact

**AI service update required; Live game-server update not required.** The Sparky service on AI needs code capable of loading the locale-bearing bundle schema and applying language-aware retrieval. The exporter/bundle builder is updated on Main for bundle creation. The game-server API contract and adapter do not change, so neither Main nor Live game-server binaries need an update or restart for this pilot.

After the service update, uploading, activating, or promoting a newly built bundle uses the existing Admin Panel workflow. Bundle-only content refreshes do not require a game-server update. If later work changes the game-facing API or adapter, that deployment impact will be called out separately before implementation.

## Out of scope

- Ingesting all OPWiki articles, generated catalogs, zones, formats, or developer documentation.
- Crawling the published website or syncing it automatically.
- Replacing structured item/robot/recipe export or live season snapshots.
- Editing OPWiki content or its publication workflow.
- Processing remaining chat-log sets as part of this pilot.
- Promoting the pilot to Live without Dev evaluation and an explicit operator action.

## Open implementation details

The implementation plan should settle the precise source-catalog schema version, CLI argument/configuration for the OPWiki root, locale metadata shape in the bundle, how schema-v4 and v5 bundles coexist during rollout, and how the Admin Panel exposes locale-aware passage diagnostics. Those decisions must preserve the approved boundaries above and avoid changing the game-server request contract.
