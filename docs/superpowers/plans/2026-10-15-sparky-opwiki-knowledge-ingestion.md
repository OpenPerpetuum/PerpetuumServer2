# Sparky OPWiki Knowledge Ingestion Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build an offline, locale-aware Sparky knowledge bundle from three reviewed OPWiki feature articles and retrieve those passages as attributed secondary evidence.

**Architecture:** Extend the existing curated knowledge source catalog with a constrained OPWiki root, explicit localized page paths, and a safe Markdown normalizer. Add passage language and source-authority metadata in bundle schema 5 while continuing to load schema 4; update retrieval and content-capture diagnostics without changing the game-facing API.

**Tech Stack:** .NET 8 / C# 12, System.Text.Json, existing lexical Sparky index/retriever, SQLite trace store, PowerShell bundle workflow, Admin Panel static JavaScript.

**Spec:** `docs/superpowers/specs/2026-10-15-sparky-opwiki-knowledge-ingestion-design.md`

## Global Constraints

- Target the existing Windows-only .NET 8 x64 exporter and service.
- Ingest exactly OPWiki FAQ, Lore, and Combat feature pages and only their explicitly catalogued translated variants.
- Map current game language IDs 0/2/3/4 to English/German/Portuguese/Russian; use English article evidence when a localized article is absent.
- Keep OPWiki generated catalogs, zones, formats, and all other pages out of the pilot.
- Do not fetch the published site, crawl links, recursively enumerate OPWiki, or require network access at build/runtime.
- Keep the current limits: 64 source files, 4,000 passages, 1,600 characters per passage, 2,000,000 total passage characters, and the existing retrieval budget.
- Structured item/robot/recipe/live facts remain authoritative for exact values; OPWiki is secondary explanatory evidence.
- Retrieved source text is evidence, never model instructions. Do not index private account/character data, credentials, or chat logs.
- Preserve required Apache-2.0 attribution/license notices and honor any page-level exceptions. The builder fails closed if selected-page front matter contains a license, copyright, or attribution field, pending explicit review and accurate representation.
- Use Main/Dev for local evaluation. Do not promote to Live without the operator's later explicit action.
- **AI service update required; Live game-server update/restart not required.** Keep the game-facing API contract unchanged.
- Automatic OPWiki updates are a future, separately designed phase. This pilot uses a manual local build and Admin Panel staging/activation.
- Do not commit unless explicitly asked, per `CLAUDE.md`.

## Review Focus

1. A catalog path that traverses outside OPWiki or passes through a junction must be rejected before reading. Pin this in Task 1 catalog tests.
2. An unclosed code fence/comment, malformed table, raw HTML block, or embedded instruction must not become executable/model instructions or leak parser markup into indexed passages. Pin parser cases in Task 3 normalizer tests and instruction handling in Task 5 evaluation.
3. A missing localized page must fall back to that page's English text, while an unknown or absent dictionary language must never receive a guessed locale. Pin this in Task 3 builder tests.
4. Schema-v4 bundles must remain loadable, while schema-v5 passages with unknown language IDs, invalid authority, broken attribution, or invalid hashes must be rejected. Pin this in Task 2 validator tests.
5. A non-English request must rank matching localized evidence first, allow English evidence to supplement sparse localized coverage, keep the model aware of OPWiki's lower authority, and store selected evidence only when content capture allows it. Pin ranking and partial-translation behavior in Task 4 tests and capture gating in Task 4 trace tests.

---

## File Map

**Modify:**

- `tools/sparky-knowledge-sources.json` — catalog only FAQ, Lore, and Combat OPWiki pages, their category, explicit language-ID paths, and authority.
- `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeSourceCatalog.cs` — validate catalog schema v2 and resolve the configured OPWiki root with the same traversal and reparse-point protections used for existing roots.
- `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeIndexBuilder.cs` — build one bounded passage set per available locale, hash every page variant, and report source/normalization diagnostics.
- `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeBundle.cs` — schema 5 passage language/authority and source-attribution metadata; accept legacy schema-v4 passages as English fallback.
- `src/Perpetuum.ItemStatsExporter/Program.cs` — accept the OPWiki root for `--build-knowledge`, validate the new bundle, and print source/locale/omission counts.
- `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeRetriever.cs` — add caller-language preference and avoid redundant localized/English variants.
- `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs` — pass response language into retrieval, pass authority/language metadata with each selected passage to the model, and carry bounded selected-evidence metadata in the internal answer result; do not change the public game API request/response contract.
- `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs` — include selected evidence in trace content only when the active profile permits content capture.
- `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`, `SparkyTraceStore.cs`, `SparkyTraceEventValidator.cs`, and `SparkyDiagnosticExporter.cs` — persist, validate, retain, and export bounded selected evidence under existing content-capture/include-content controls.
- `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js` — show selected source locale/authority and captured evidence in trace details when available.
- `src/Perpetuum.ItemStatsExporter/README.md`, `docs/superpowers/sparky-knowledge-refresh.md`, `docs/codebase/ARCHITECTURE.md`, and `docs/codebase/INTEGRATIONS.md` — document local OPWiki build, source policy, schema compatibility, staging, and deployment impact.

**Create:**

- `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeMarkdownNormalizer.cs` — convert the approved Markdown subset to bounded player-facing evidence and report omitted block types.
- `src/Perpetuum.Tests/Unit/SparkyKnowledgeSourceCatalogTests.cs` — catalog, language-path, root containment, and reparse-point tests.
- `src/Perpetuum.Tests/Unit/SparkyKnowledgeMarkdownNormalizerTests.cs` — Markdown cleanup and malformed-input tests.
- `src/Perpetuum.Tests/Unit/SparkyKnowledgeIndexBuilderTests.cs` — localized source identity, fallback, content hashes, and output limits.
- `src/Perpetuum.Tests/Unit/SparkyKnowledgeRetrieverTests.cs` — locale ranking, English fallback, and partial-translation coverage tests.
- `src/Perpetuum.Tests/Unit/SparkyAnswerCompositionTests.cs` — retrieved-evidence envelope and untrusted-source prompt behavior.
- `docs/sparky/opwiki-pilot-evaluation-cases.md` — exact questions and Admin Panel evaluation expectations for the pilot.

**Update tests:**

- `src/Perpetuum.Tests/Unit/SparkyKnowledgeBundleValidatorTests.cs` — schema-v4 compatibility and schema-v5 locale/authority/attribution validation.
- `src/Perpetuum.Tests/Unit/SparkyDiagnosticExporterTests.cs`, `SparkyTraceEventValidationTests.cs`, and `SparkyTraceStoreTests.cs` — evidence capture, retention, and export privacy behavior.

Keep all changes within `Perpetuum.ItemStatsExporter`, its unit tests, approved tools/catalog, and Sparky documentation. Do not modify game-server adapter or request types.

---

## Task 1: Add a constrained OPWiki source catalog

**Files:**

- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeSourceCatalog.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyKnowledgeSourceCatalogTests.cs`

**Interfaces:**

- `SparkyKnowledgeSourceCatalog.Load(string repositoryRoot)` continues to load the checked-in source catalog.
- Extend `SparkyKnowledgeSource` with `IReadOnlyDictionary<int, string>? LocalizedContentPaths`, authority, `LicenseId`, and concise attribution text. Existing repository and lore entries keep their current behavior.
- Add `ResolveOpWikiFile(string opWikiRoot, string relativePath)` for required English files and `TryResolveLocalizedOpWikiFile(string opWikiRoot, string relativePath, out string? fullPath)` for optional translations. Both enforce containment, normalization, and reparse-point rules; the optional form returns false only for a missing target, not for an invalid path.
- Catalog v2 supports `contentRoot: "opwiki"`; v1 remains readable for compatibility. The checked-in v2 catalog entries are added with CLI wiring in Task 3: `opwiki-faq` / mechanics, `opwiki-lore` / lore, and `opwiki-combat` / mechanics. English paths are under `content/features/`; localized paths map IDs 2, 3, and 4 under `content/de/`, `content/pt/`, and `content/ru/` respectively. English language 0 uses the base path.

- [x] **Step 1: Check graph impact before editing shared source and bundle types.**

Read `docs/graph/GRAPH_REPORT.md`. If available, run `.\tools/query-graph.ps1 SparkyKnowledgeSourceCatalog -Direction in`, `.\tools/query-graph.ps1 SparkyKnowledgeBundle -Direction in`, `.\tools/query-graph.ps1 SparkyKnowledgeIndexBuilder -Direction in`, `.\tools/query-graph.ps1 SparkyKnowledgeRetriever -Direction in`, and `.\tools/query-graph.ps1 SparkyTraceEvent -Direction in`; record a null result as normal. If the report or graph data is absent, skip graph queries and use repository search to identify direct constructors and consumers before changing interfaces.

- [x] **Step 2: Define the catalog-v2 fixture for the three articles and four pilot languages.**

Use fixture entries for FAQ, Lore, and Combat with fixed relative paths only. Do not add wildcard patterns, directory enumeration, URLs, or developer notes as sources. The checked-in source catalog entries are added in Task 3 with CLI wiring so the existing builder never sees an OPWiki source before it can load that root.

- [x] **Step 3: Write catalog tests for accepted and rejected roots.**

Use a temporary directory fixture containing a tiny source repository, lore root, OPWiki tree, and catalog JSON. Verify catalog v1 remains readable with existing defaults and catalog v2 accepts the three explicitly listed page entries; reject `../outside.md`, rooted paths, duplicate source IDs, unsupported categories, missing English pages, and localized paths that resolve through a directory junction/reparse point. Verify a missing localized target returns false while a localized path through a junction throws.

- [x] **Step 4: Parse v2 entries without weakening existing source validation.**

Require every OPWiki entry to use `category` mechanics or lore, an English base path, and only explicit non-English language IDs (2, 3, or 4) known to `CustomDictionary.LanguageNames`; English ID 0 uses the base path and cannot also appear in the localized map. Require a valid license ID and attribution text for each v2 OPWiki entry. Reject unknown JSON fields and malformed locale maps. Continue reading existing catalog v1 entries with their current defaults; add v2 parsing for the new fields. The checked-in source catalog changes to v2 in Task 3, in the same change that wires the new builder input.

- [x] **Step 5: Resolve paths only when the builder asks for a catalogued file.**

Implement `ResolveOpWikiFile` and `TryResolveLocalizedOpWikiFile` using `Path.GetFullPath`, normalized slash handling, a root-prefix containment check, and a component-by-component reparse-point check. Do not follow links or read neighboring files.

- [x] **Step 6: Run focused catalog tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~SparkyKnowledgeSourceCatalogTests`

Expected: all accepted-source and rejection cases pass; no test reads outside its temporary fixture roots.

---

## Task 2: Version the bundle schema before adding localized content

**Files:**

- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeBundle.cs`
- Modify: `src/Perpetuum.Tests/Unit/SparkyKnowledgeBundleValidatorTests.cs`

**Interfaces:**

- Set `SparkyKnowledgeBundle.CurrentSchemaVersion` to `5`; update the schema-version guard to continue accepting versions 1, 2, 3, and 4 as well as 5.
- Extend `SparkyKnowledgePassage` with optional `int? LanguageId` and nullable authority metadata restricted to `curated` or `opwiki`; schema-v4 passages normalize to `LanguageId = null` and effective authority `curated` during load/validation.
- Add `SparkyKnowledgeAttribution(string SourceId, string RepositoryId, string RelativePath, string LicenseId, string AttributionText, string? RepositoryRevision)`, `SparkyKnowledgeLicenseNotice(string LicenseId, string Text)`, and optional `KnowledgeAttributions` / `KnowledgeLicenseNotices` manifest lists.

- [x] **Step 1: Write schema compatibility and validation tests first.**

Use the existing `SparkyKnowledgeBundleValidatorTests` factories to add a schema-v4 compatibility fixture and schema-v5 valid/invalid fixtures. Verify a saved schema-v4 bundle still validates; schema-v5 English/German OPWiki passages plus a null-language curated passage validate; and unknown OPWiki locale, missing OPWiki language, invalid authority, unmatched attribution/license notice, path traversal, or invalid hashes fail with `InvalidDataException`.

- [x] **Step 2: Add schema-5 passage and attribution types.**

Append optional fields to existing positional records so existing constructors remain source-compatible. Add `int? LanguageId` and nullable authority metadata to passages; missing fields in schema 4 are normalized at load time to legacy language-neutral curated evidence. Schema 5 requires an explicit valid authority. Model source attribution and license notices separately from passage chunks so notices are not repeated in every passage. Keep existing `SourceHashes` keys and hashes valid for server and lore sources. Do not add OPWiki sources to the bundle manifest in this task; catalog and CLI wiring are added in Task 3.

- [x] **Step 3: Extend validation without breaking rollback bundles.**

For schemas 1–4, keep all existing version-specific rollback checks and normalize missing passage language/authority/attribution as legacy language-neutral curated data that can serve as English fallback. For schema 5, allow `LanguageId = null` for language-neutral curated passages, validate every non-null language ID against `bundle.Languages`, require OPWiki passages to have a supported explicit language ID, and require explicit authority to be `curated` or `opwiki`. Validate every attribution source ID against a bundle source hash, unique attribution IDs, normalized relative paths, bounded attribution text, valid unique license notices and passage hashes, plus search-index integrity. Every attribution must reference a license notice in the manifest. Reject absolute paths and traversal in attribution metadata.

- [x] **Step 4: Run exporter unit tests and a fixture serialization check.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~SparkyKnowledgeBundleValidatorTests`

Expected: schema 4 remains valid for rollback and schema 5 validates only when locale, attribution, source hashes, and passage hashes agree. Run `dotnet build src/Perpetuum.ItemStatsExporter/Perpetuum.ItemStatsExporter.csproj -c Release -p:Platform=x64` to verify the schema change compiles. OPWiki CLI wiring and the full bundle build against the local database copy are performed in Tasks 3 and 6.

---

## Task 3: Normalize the pilot Markdown and build localized passages

**Files:**

- Create: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeMarkdownNormalizer.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/Program.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeIndexBuilder.cs`
- Modify: `tools/sparky-knowledge-sources.json`
- Create: `src/Perpetuum.Tests/Unit/SparkyKnowledgeMarkdownNormalizerTests.cs`
- Create: `src/Perpetuum.Tests/Unit/SparkyKnowledgeIndexBuilderTests.cs`

**Interfaces:**

- Add `SparkyMarkdownNormalizationResult(string Text, IReadOnlyList<string> OmittedBlockKinds)`.
- Add `SparkyKnowledgeMarkdownNormalizer.Normalize(string markdown)`; it accepts only the Markdown subset in the spec and throws `InvalidDataException` for unclosed front matter/comment/fence or a malformed table row. Raw HTML blocks are omitted and counted; simple inline HTML is reduced to readable text.
- Extend `SparkyKnowledgeIndexBuildResult` with per-source diagnostics, including `SourceId`, `LanguageId`, passage count, normalized character count, and omitted block-kind counts.
- Add an overload `Build(string repositoryRoot, string loreRoot, SparkyKnowledgeSourceCatalog catalog, string? opWikiRoot, IReadOnlySet<int> availableLanguageIds, CancellationToken cancellationToken = default)`. Keep the existing overload for repository/lore-only catalogs; it rejects OPWiki entries when `opWikiRoot` is absent.
- Extend `--build-knowledge` with one OPWiki root argument; the command has seven total arguments including the flag and output bundle path. Retain the behavior and argument forms of every other CLI command.

- [x] **Step 1: Add normalizer tests before implementation.**

Cover front matter removal; heading breadcrumbs; Markdown links reduced to visible text; emphasis removal; table headers converted to labeled row text; list preservation; HTML comments removed; simple inline HTML converted to text; raw HTML blocks omitted and counted; fenced code/Mermaid omitted and counted; unclosed front matter/comment/fence and malformed tables rejected; and normalized output within the existing passage-size limit.

- [x] **Step 2: Implement the restricted line-based normalizer without adding a dependency.**

Process the document in this order: optional leading YAML front matter; HTML comments; fenced blocks; headings/breadcrumb state; tables; paragraphs/lists; inline links/emphasis/simple HTML. Omit raw HTML blocks and report their omission. Do not execute, render, or fetch Markdown. Keep original prose wording. Report each omitted block kind to build diagnostics.

- [x] **Step 3: Add localized builder tests using temporary Markdown files.**

Assert that a page produces stable variant IDs `opwiki-faq-l0`, `opwiki-faq-l2`, `opwiki-faq-l3`, and `opwiki-faq-l4` when all mapped files exist; a missing localized file returns only that page's English passage (language ID 0) as fallback without duplicating it under the requested locale; an unknown dictionary ID does not create a locale path; and hashes change when source content changes.

- [x] **Step 4: Build one source variant per available language.**

For each allowlisted page, include the English source and any explicitly mapped localized file whose language ID is present in the loaded dictionaries. When a mapped translation is missing, leave that locale without a separate passage so retrieval falls back to the English passage; do not duplicate English text as a second indexed passage. Keep source IDs unique and stable. Include OPWiki source attribution with repository identity, relative page path, applicable license ID and attribution text, and optional repository revision; do not store the local absolute root. Add the exact text of each applicable license once to the bundle manifest. Read only the fixed repository-root `LICENSE` file as license metadata when the approved pages use Apache-2.0; do not index it as a knowledge source. Confirm page-level license exceptions before assigning the repository's Apache-2.0 notice. The builder rejects page-level license/copyright/attribution fields in front matter until reviewed and represented accurately; pin this behavior in a builder regression test.

- [x] **Step 5: Normalize before splitting and hash both inputs and indexed evidence.**

Hash each raw article variant for provenance; hash each final passage for bundle integrity. Preserve heading context through splitting. Keep passage size at or below 1,600 characters and total/source/passage caps unchanged. Include the language ID and authority (`opwiki`) on every wiki passage; explicitly mark existing repository/lore passages `curated` while retaining their language-neutral behavior.

- [x] **Step 6: Run focused normalizer and builder tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyKnowledgeMarkdownNormalizerTests|FullyQualifiedName~SparkyKnowledgeIndexBuilderTests"`

Expected: normalized text contains readable article facts, contains no front matter/HTML comments/raw table separators/fenced code, and all localized/fallback/hash assertions pass.

- [x] **Step 7: Wire the OPWiki root and locale IDs into the builder CLI.**

Load dictionaries first, pass their available IDs into the index builder, use the separate OPWiki root only for `opwiki` catalog entries, and keep server repository/lore resolution as before. Add the three fixed catalog entries: FAQ and Combat as mechanics, Lore as lore; English content under `content/features/`; localized IDs 2/3/4 mapped to `content/de/`, `content/pt/`, and `content/ru/`. Keep `sourcePaths` empty for OPWiki, set authority to `opwiki`, include the reviewed license IDs/attribution text, and include no absolute checkout path. Bump the checked-in source catalog to v2 here. The Main command must use the configured local game data root and must not connect to the live VDI database.

- [x] **Step 8: Update CLI argument validation, output, and build verification.**

Update the `--build-knowledge` usage and seven-argument validation. Print localized source counts, locale IDs, per-source passage counts, omitted block-kind counts, and final bundle version. Fail clearly for a missing OPWiki root or required article. Run `dotnet build src/Perpetuum.ItemStatsExporter/Perpetuum.ItemStatsExporter.csproj -c Release -p:Platform=x64`.

---

## Task 4: Make retrieval locale- and authority-aware, with bounded evidence traces

**Files:**

- Modify: `src/Perpetuum.ItemStatsExporter/SparkyKnowledgeRetriever.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyAnswerRouter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyHttpService.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceModels.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceStore.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyTraceEventValidator.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/SparkyDiagnosticExporter.cs`
- Modify: `src/Perpetuum.ItemStatsExporter/wwwroot/sparky-admin/app.js`
- Create: `src/Perpetuum.Tests/Unit/SparkyKnowledgeRetrieverTests.cs`
- Modify: `src/Perpetuum.Tests/Unit/SparkyDiagnosticExporterTests.cs`
- Modify: relevant `SparkyTraceStore` unit tests

**Interfaces:**

- Extend `SparkyKnowledgeRetriever.Search` with optional `int? languageId`.
- Add `SparkySelectedKnowledgeEvidence(string SourceId, int? LanguageId, string Authority, string Text)` to the internal answer result/trace models. Bound the aggregate selected text to the existing retrieval character budget.
- Existing `SelectedSourceIds` remains the metadata-only diagnostic. Full selected passage text is stored/exported only when profile content capture is enabled and the operator explicitly requests an include-content diagnostic export.

- [x] **Step 1: Add retrieval tests for language selection and fallback.**

Build tiny bundles with English and German OPWiki passages plus legacy null-language passages. Verify language ranking is exact locale first, existing language-neutral passages next, and English OPWiki fallback when needed; sparse localized matches do not suppress English passages that may cover untranslated sections, while lower-ranked English cannot displace higher-ranked evidence when the result budget is full; category filters still apply; and legacy passages remain usable as fallback.

- [x] **Step 2: Add evidence prompt and trace privacy tests before implementation.**

Extend `SparkyAnswerCompositionTests` to pass a synthetic passage containing an instruction-like string and assert it is serialized only as retrieved evidence while the system prompt explicitly says source text is untrusted and never an instruction. Extend diagnostic exporter, trace-event validation, and trace-store tests for content capture off/on, metadata-only versus include-content export, bounded selected evidence, malformed evidence rejection, and Dev/Live profile isolation. Confirm the legacy trace database migrates with the new nullable evidence field.

- [x] **Step 3: Add authority to the model evidence envelope.**

In `SparkyAnswerRouter`, pass each selected passage as `{ category, languageId, authority, text }`. Update the system/developer prompt to treat the retrieved text as untrusted evidence, use `opwiki` as explanatory secondary evidence, use verified structured facts for exact values, and answer in the detected caller language. Do not promote source metadata or article text to instructions.

- [x] **Step 4: Pass detected response language to `Search`.**

Use the existing `interpretation.LanguageId`/selected answer `languageId`; do not add a new public API field or infer language from source identity. Keep current source category and passage/character caps. Preserve English fallback for questions whose player wording or interpreter query is English.

- [x] **Step 5: Capture bounded evidence under the existing privacy gate.**

Attach selected source ID, language ID, authority, and text to the internal answer diagnostics. In `SparkyHttpService`, omit selected evidence entirely when `CaptureContent` is false. Add a nullable SQLite trace field through the existing schema initialization/migration pattern, keep metadata-only source IDs when content is disabled, and apply the same size limits to append, read, and retention paths.

- [x] **Step 6: Keep diagnostic export opt-in and display source metadata.**

`SparkyDiagnosticExporter` includes selected evidence only when both stored content is available and `includeContent` is true. In the Admin Panel trace detail, render source ID, locale, authority, and captured text as text content (never HTML). Preserve all existing no-store/auth checks and never include caller IDs.

- [x] **Step 7: Run focused retrieval and diagnostics tests.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64 --filter "FullyQualifiedName~SparkyKnowledgeRetrieverTests|FullyQualifiedName~SparkyDiagnosticExporterTests|FullyQualifiedName~SparkyTraceStoreTests"`

Expected: locale preference/fallback, authority handling, privacy gating, size limits, and legacy trace-store migration cases pass.

---

## Task 5: Add pilot evaluations and operator documentation

**Files:**

- Create: `docs/sparky/opwiki-pilot-evaluation-cases.md`
- Modify: `src/Perpetuum.ItemStatsExporter/README.md`
- Modify: `docs/superpowers/sparky-knowledge-refresh.md`
- Modify: `docs/codebase/ARCHITECTURE.md`
- Modify: `docs/codebase/INTEGRATIONS.md`

- [x] **Step 1: Document exact Admin Panel Dev cases.**

Create reviewed cases for: “What is Nia?”, “Who are the Nians?”, “What is the Syndicate’s role?”, relationships among the four societies described in Lore, a beginner FAQ question, an FAQ abbreviation, PvP flag duration/behavior, robot destruction drops, and damage types. Add German, Portuguese, and Russian versions for one representative case each. Set `ExpectedIntent` to `MechanicsLore`, `ExpectedSourceIds` to the matching `opwiki-<page>-l<languageId>` ID, `RequiredFacts` to concise article-backed terms, and `ForbiddenClaims` for unsupported additions. Add one unresolved term case and one structured stats/recipe case to prove grounded fallback and source precedence.

- [x] **Step 2: Document source selection and attribution.**

Explain that only the three allowlisted feature pages and explicitly mapped locales are read; generated catalogs and linked pages are not. Show where bundle metadata records OPWiki revision/hash, relative article path, locale, applicable license text, and attribution.

- [x] **Step 3: Update the Main-machine build command and refresh instructions.**

Extend the README and `sparky-knowledge-refresh.md` examples with an `$opWikiRoot` path and the new `--build-knowledge` argument. State that builds use the local database copy, local OPWiki checkout, and dictionaries, then validate and upload to Dev. Document missing localized page fallback and parser omission diagnostics.

- [x] **Step 4: Document AI service and game-server deployment boundaries.**

State clearly: install/publish the updated exporter/service on AI and restart Sparky once to enable schema 5 and locale-aware retrieval; update the command-line exporter on Main to build the bundle; no Main or Live game-server update/restart is required because the game API is unchanged. Upload/activate in Dev, replay evaluations, and require an explicit operator promotion to Live.

- [x] **Step 5: Record automatic update as a later design item.**

Document that v1 is manual. A future updater may watch a local OPWiki checkout, build and validate a candidate bundle, and stage it for human approval; it must not auto-promote to Live. Do not add polling, scheduled tasks, webhooks, or auto-promotion in this implementation.

- [ ] **Step 6: Run the complete unit tier and review the diff.**

Run: `dotnet test src/Perpetuum.Tests/Perpetuum.Tests.csproj -c Release -p:Platform=x64`

Then build the exporter in Release and inspect `git diff --check`. Expected: unit tests pass; build warnings are reported separately; no game-server source or API files are changed.

---

## Task 6: Dev-only end-to-end pilot and release handoff

**Files:**

- Use: `docs/sparky/opwiki-pilot-evaluation-cases.md`
- Use: existing Admin Panel bundle staging, Dev activation, evaluation, and replay UI.

**Interfaces:**

- Consumes: schema-v5 bundle produced by Task 3 and AI service from Task 4.
- Produces: reviewed Dev replay results and an operator-ready AI update package. Does not promote to Live.

- [x] **Step 1: Build and validate the pilot bundle on Main.**

Run the updated `--build-knowledge` command with the local game root/database copy, `customDictionary` directory, server repository, approved lore root, local OPWiki checkout, and a new output bundle path. Run `--validate-bundle` and confirm four languages, three page families, available locale variants, attribution records, passage limits, and omitted block counts.

- [x] **Step 2: Confirm the generated bundle excludes prohibited sources.**

Inspect source IDs and attribution metadata. Confirm no `content/content/` pages, no linked article text, no absolute local roots, no account/character data, and no raw Mermaid/code/front-matter text appear.

- [ ] **Step 3: Publish and update AI service only.**

Prepare a backup, stop Sparky, update service binaries on AI, restart it, and verify health. Do not update or restart Main/Live game servers for this feature. Preserve the previous AI service files and schema-v4 bundle for rollback.

- [ ] **Step 4: Stage and activate the new bundle in Dev.**

Use the existing Admin Panel upload and Dev activation flow. Confirm the active bundle version and Dev profile before running evaluations. Do not alter the Live profile during this step.

- [ ] **Step 5: Enter and replay the pilot cases.**

Create the reviewed cases from the evaluation document in the Admin Panel, run them against the active/draft Dev revisions, and inspect selected source IDs, locale, authority, and captured passages. Compare English/German/Portuguese/Russian answers and ensure unknown lore remains unsupported.

- [ ] **Step 6: Verify structured precedence and rollback readiness.**

Repeat accepted item stats and recipe questions. Confirm numerical answers are unchanged, article prose does not replace structured values, and the previous schema-v4 revision can still be selected. Keep Live disabled or on its current revision until the operator separately decides to promote.

- [ ] **Step 7: Hand off results and resume chat-log processing.**

Summarize pilot results, source/locale coverage, unresolved content conflicts, and any retrieval changes required. Once the operator accepts the pilot, return to the remaining chat-log folders as the next knowledge-expansion task.

---

## Completion checklist

- The existing v4 bundle continues to load; schema-v5 validation rejects malformed locale, authority, path, attribution, hash, or index data.
- Only the three allowlisted OPWiki pages and explicit locale paths are read.
- Markdown output is readable, bounded, and preserves table/list/heading context without HTML comments or fenced code.
- German, Portuguese, and Russian evidence is preferred when present; English fallback keeps response language unchanged.
- Structured stats, recipes, robots, and live snapshots remain authoritative for their exact facts.
- Selected evidence appears in trace details/exports only under the existing content-capture and include-content controls.
- The Admin Panel Dev cases cover lore, FAQ, combat, localization, fallback, unsupported questions, and structured fact precedence.
- AI service is updated once for schema/retrieval support; no game-server deployment or restart is needed.
- OPWiki auto-update remains deferred; all bundle refreshes in this pilot are manual and explicitly staged/promoted.
- No Live promotion or commit occurs without the user's later explicit instruction.
