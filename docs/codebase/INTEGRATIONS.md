# External Integrations

**Analysis Date:** 2026-05-11

## Databases

**Microsoft SQL Server:**
- The sole data store for all game state, accounts, entities, missions, market, production, standings, characters, corporations, seasons, and more
- Connection string stored in `perpetuum.ini` (GameRoot directory), surfaced via `GlobalConfiguration.ConnectionString`
- Client: `Microsoft.Data.SqlClient` 6.0.1
- Access layer: `src/Perpetuum/Data/DbQuery.cs` (fluent query builder), `src/Perpetuum/Data/Db.cs` (static factory), `src/Perpetuum/Data/Database.cs` (table cache utilities)
- Auto-detects inline SQL vs stored procedures by presence of spaces in command text
- Transactions: `System.Transactions.TransactionScope` with `ReadCommitted` isolation; distributed transactions enabled at startup in `src/Perpetuum.Bootstrapper/PerpetuumBootstrapper.cs`
- Schema documentation: `docs/db_structure/` — authoritative source; includes tables, stored procedures, views, functions, data types
- Admin tool (`src/Perpetuum.AdminTool/`) connects directly using its own `Microsoft.Data.SqlClient` reference

## Network Protocols

**Custom game protocol (GenXY / GenxyString):**
- Binary wire format defined in `src/Perpetuum/GenXY/`
- `GenxyReader` / `GenxyWriter` for serialization; `GenxyConverter` for registering custom type converters
- All client ↔ server game traffic uses this protocol
- Type converters registered at startup (e.g., `Character` → `int` id)

**Encrypted TCP:**
- `src/Perpetuum/Network/EncryptedTcpConnection.cs` — XOR stream cipher with rolling key (fixed seed bytes `0xCA`/`0xAC`)
- `src/Perpetuum/Network/TcpConnection.cs` — base TCP framing
- `src/Perpetuum/Network/ClientConnection.cs` — client session wrapper
- Game listens on port defined by `GlobalConfiguration.ListenerPort`; each zone has its own additional listener port (configured in `perpetuum.ini`)

**HTTP (outbound):**
- `src/Perpetuum/Network/Http.cs` — simple `WebClient.UploadValues` POST helper (`User-Agent: PerpetuumServer/1.0`)
- Used for webhook and external notification calls (deprecated `WebClient` API; suppresses `SYSLIB0014` warning)
- Discord webhook integration: `GlobalConfiguration.WebHookId` and `GlobalConfiguration.WebHookOAuth`

**Cryptography:**
- RSA: custom implementation at `src/Perpetuum/Rsa.cs` — hardcoded modulus key bytes; used for client authentication handshake
- RC4: custom stream cipher at `src/Perpetuum/Rc4.cs` — used for session key exchange

## External Services

**Steam (Valve):**
- Native DLL interop: `sdkencryptedappticket64.dll` (Steamworks SDK, x64)
- Used to authenticate players via encrypted app tickets
- Implementation: `src/Perpetuum/Services/Steam/SteamHelper.cs`
- Config: `GlobalConfiguration.SteamAppID` (int) and `GlobalConfiguration.SteamKey` (byte[])
- The DLL must be present in the working directory; P/Invoke calls via `[DllImport]`

**Discord:**
- Library: `Discord.Net` 3.17.4 (`DiscordSocketClient`)
- Gateway intents: `AllUnprivileged | MessageContent`
- Bidirectional bridge between in-game chat channels and Discord channels
- Perpetuum → Discord: messages forwarded in `src/Perpetuum/Services/EventServices/EventListenerService.cs`
- Discord → Perpetuum: handled by `src/Perpetuum/Services/EventServices/EventProcessors/DiscordIntegrationHandler.cs`
- Channel mapping stored in DB via `IChannelManager.GetChannelNameByDiscordId()`
- Config: `GlobalConfiguration.DiscordBotToken`, `GlobalConfiguration.OpHelpChannelId`, `GlobalConfiguration.WebHookId`, `GlobalConfiguration.WebHookOAuth`
- Integration is optional; bot token left empty disables it

**Sparky local knowledge service:**
- `Perpetuum.ItemStatsExporter --build-knowledge` runs on the Main development machine and combines the local database copy, included custom dictionaries, and the reviewed `tools/sparky-knowledge-sources.json` allowlist into a versioned bundle. The allowlist includes two mechanics summaries, eleven named lore files, and exactly three OPWiki feature pages (FAQ, Lore, Combat) with explicit English/German/Portuguese/Russian paths. It does not crawl links or enumerate the wiki. The AI PC receives only this bundle and has no live database or source-repository access.
- The two curated mechanics passages are stored under `docs/sparky/knowledge/` and hashed together with their supporting gameplay source files. Eleven specifically named lore files under `E:\Perpetuum-lore` and the three OPWiki pages are also allowlisted and hashed from their content. OPWiki passages have locale and secondary-source authority metadata plus relative-path attribution and Apache-2.0 notices; absolute local paths are not included in the bundle. Retrieval prefers the caller locale and then English fallback; structured game facts remain authoritative for exact values. The AI PC receives only the resulting passages and hashes, never the source path.
- The AI-machine API uses the offline bundle; it does not query the live game database.
- The game server reaches `https://127.0.0.1:5080/v1/answer` through the established reverse SSH tunnel. The API remains bound to loopback and validates a bearer token in addition to SSH/TLS.
- `GlobalConfiguration.EnableSparky` defaults to `false`. Other `Sparky*` settings in `perpetuum.ini` tune the loopback URL, request timeout, answer/message caps, bounded queue, worker count, per-caller pending limit, context lifetime/capacity, sender character, and optional question/answer content logging.
- `sparkyLogQuestionAndAnswerContent` defaults to `false`. When explicitly enabled, the game server logs sanitized question and final response text with a local request number; it does not log caller or channel IDs. Enable only for local diagnostics, then turn it off.
- The bearer token is stored separately under `%ProgramData%\Sparky\vdm-client-settings.json`, encrypted with machine-scope DPAPI, and ACL-restricted to the explicitly configured game-server service identity, SYSTEM, and local Administrators.
- Only the question, optional public item display name, and supported language ID cross the API boundary. Game/Discord identities, channel IDs, account data, online state, and session state remain local to the game server. No player identifiers or private data enter LM Studio prompts.
- `/health` returns the active Dev bundle version prefix. `tools/Refresh-SparkyKnowledge.ps1` validates and stages an immutable bundle in the AI machine's protected catalog; select and activate the version in the admin panel without restarting the Sparky service. The profile revision keeps the previous bundle available for rollback.
- Game answers bypass Discord mirroring; Discord answers return only to the source channel and disable mentions. Offline in-game callers receive character mail.
- The separate admin listener runs on AI loopback port 5081; Main reaches it through a second restricted reverse SSH forward on its own loopback port 5082. Its token is distinct from Dev/Live game API tokens. Hot profile edits and feedback/replay are stored locally in the AI SQLite trace store; replay has no platform-delivery path.
- The AI-only Admin Panel exposes a bounded Knowledge explorer for the exact selected bundle/profile revision and a deterministic trace Decision path with searchable glossary explanations. Generated bundle facts, dictionary text, source passages, and live season snapshots are read-only in the panel. Profile schema v3 supports only provenance-noted aliases to existing item/robot/module/NPC records and short curated mechanics/lore passages as immutable Dev overlays; active requests and replay use their own profile revision snapshot. Live changes only through explicit Dev promotion or rollback. These tools do not read game databases or add a game API contract.
- Current season updates use `PUT /v1/live-knowledge/current` and `POST /v1/live-knowledge/current/refresh`; season finals use `POST /v1/live-knowledge/seasons/{seasonId}/finalize`. The existing HTTPS/reverse SSH path and bearer token are reused; the authenticated token selects Dev or Live, and each body is capped at 256 KiB with matching operation/hash acknowledgements.
- `SeasonService` builds updates from its five-minute cache and reuses the filtered public ranking data already loaded hourly for announcements. The bounded current channel keeps only the newest update. Final results are asynchronously flushed to `<GameRoot>\logs\sparky-live-knowledge-outbox.jsonl` (2 MiB/256-record limit) and retried until acknowledged. The game process identity must be able to write this local file; no file or network operation runs in `Update`.
- AI stores supplemental live evidence in `live-knowledge.db` beside the trace database. Current facts expire according to the profile's configurable snapshot age (15-minute default); hash-matched heartbeats refresh unchanged facts every five-minute cache tick. This freshness age measures snapshot receipt; rank and point values can be up to one hourly leaderboard calculation old. Archived finals stay available after current facts become stale. The metadata-only panel route is `GET /admin/api/live-knowledge/status?environment=Dev|Live`.
- Dev replay can select the synthetic `season-sample-v1` fixture. One immutable fixture view is shared by Active and Draft and is never written to the durable store; Live replay rejects fixtures. Main uses Dev and VDI uses Live. Older seasons are not backfilled by this release, and VDI deployment/restart must be scheduled separately.
- The Dev/Live profile editor validates bounded conversation-message/character limits and answer temperature/top-p. Existing schema-v1 profile JSON is lazily upgraded with conservative defaults; activation and rollback stay profile-scoped.
- OPWiki's initial schema-5 rollout updates the AI command-line exporter and Windows service once. Subsequent wiki content-only refreshes rebuild a bundle on Main, then stage and activate it in Dev; they do not require game-server updates. Wiki polling, automatic activation, and Live promotion remain manual/deferred.
- Reviewed evaluation cases can contain ordered multi-turn dialogue and per-turn scope, intent, entity, source, required-fact, and forbidden-claim expectations. Replay creates new independent context for every case and separately for Active and Draft, and exposes per-turn query, evidence, answer, model, revision, bundle, and tuning details. Existing one-question cases are read as one-turn cases through additive columns; migration does not rewrite historical rows.
- Implementation and operator steps: `src/Perpetuum/Services/Sparky/`, `src/Perpetuum.ItemStatsExporter/`, `docs/superpowers/sparky-admin-panel-operations.md`, `docs/superpowers/sparky-tuning-workbench-operations.md`, `docs/superpowers/sparky-knowledge-refresh.md`, and `docs/superpowers/sparky-vdm-client-setup.md`.

**Sparky passive question capture (local pilot):**
- `SparkyQuestionCaptureEnabled` is a separate opt-in from `EnableSparky`, defaults to `false`, and captures likely questions only from the four explicitly configured Discord channel IDs. The game path uses each mapped channel's Discord ID, so an in-game post is recorded as `Game` before its Discord mirror; bot-authored messages are ignored to prevent duplicates.
- `SparkyQuestionCaptureDurationHours` defaults to 48 and accepts 1–48 hours. The original UTC start and expiry are stored beside the archive and survive restarts without extending the session. `SparkyQuestionCapturePath` defaults to `<GameRoot>\logs\sparky-question-capture.jsonl`; its metadata is `<archive path>.session.json`. Both paths must be on a local drive.
- Each durable JSONL line stores `capturedAtUtc`, `source`, `channel`, and `text`. It omits author names and platform/account/channel/message IDs, replaces raw Discord user mention tokens, and can still contain names or other details players typed into the message. Accepted lines are flushed to disk synchronously; capture failures disable capture without blocking chat delivery.
- Discord capture requires the Discord Message Content privileged intent to be enabled in the Developer Portal. Captured text stays on the local development machine and is not sent to Sparky, LM Studio, or another service. Keep this pilot disabled on VDI.
- Configuration and lifecycle steps: `docs/superpowers/sparky-question-capture.md`.

**UPnP / NAT Traversal:**
- Library: `SharpOpenNat` 4.0.17
- Attempts to map game and zone TCP ports on router via UPnP protocol
- Controlled by `GlobalConfiguration.EnableUpnp` (opt-in)
- Wired in `src/Perpetuum.Bootstrapper/PerpetuumBootstrapper.cs` (`TryInitUpnp`)

## File System

**GameRoot directory** (path from `appsettings.json` → `GlobalConfiguration.GameRoot`):
- `perpetuum.ini` — main server config: SQL connection string, ports, zone config, feature flags (stored as `GlobalConfiguration` JSON)
- `Sparky*` entries in `perpetuum.ini` contain only non-secret game-side settings; Sparky remains disabled unless `enableSparky` is explicitly true. Question and answer text logging remains off unless `sparkyLogQuestionAndAnswerContent` is explicitly true.
- Zone terrain data and map files — loaded by `src/Perpetuum/Zones/Terrains/`
- Robot templates and definition data — referenced at startup via `EntityDefault` / `IEntityDefaultReader`
- `src/Perpetuum/IO/IFileSystem.cs` — abstraction over file I/O; implementations at `src/Perpetuum/IO/FileSystem.cs`

**Log files:**
- Custom file logger: `src/Perpetuum/Log/Loggers/FileLogger.cs`
- Composite logger: `src/Perpetuum/Log/Loggers/CompositeLogger.cs` — fan-out to multiple targets (file, console, buffered)
- Channel chat logs: `src/Perpetuum/Services/Channels/ChannelLogger.cs`
- Corporation action logs: `src/Perpetuum/Common/Loggers/` (transaction logger)

**Sparky protected settings:**
- `%ProgramData%\Sparky\vdm-client-settings.json` — machine-scope DPAPI-protected API token; the provisioning script applies explicit service-account, SYSTEM, and Administrators ACLs
- Never copy the AI PC private key or TLS private key to the game server; the operator setup guide requires confirming the real service identity before provisioning

**Admin Tool data files** (`src/Perpetuum.ServerService2/`):
- `admincreds.json` — admin credentials for the WPF Admin Tool (local only, not committed to production)
- `localserverinfo.json` — local server metadata

**Build output:**
- `bin/x64/Release/net8.0/` — all compiled assemblies and native DLLs (including `sdkencryptedappticket64.dll`)

---

*Integration audit: 2026-05-11*
