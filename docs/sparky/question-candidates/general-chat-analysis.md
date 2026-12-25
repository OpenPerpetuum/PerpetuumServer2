# General chat question-candidate analysis

This is a privacy-reduced planning note from the historical General chat logs. It is not a Sparky knowledge source, an answer-quality evaluation set, or a count of confirmed questions.

## Scope and method

- Read 2,841 daily log files from `G:\PerpetuumServer\data\chatlogs\channels\General chat`, covering 2018-01-26 through 2026-10-12.
- Parsed 259,832 chat lines and filtered 27,748 obvious system notices, joins/leaves, and known announcement text.
- Retained Discord-mirrored lines for topic discovery. There were 5,269 lines marked as Discord; the analysis did not attempt to deduplicate those against any corresponding in-game messages.
- A candidate was a remaining message containing `?` or beginning with a common question cue. That broad heuristic selected 29,281 messages, many of which are casual conversation or replies.
- Topic counts below are overlapping lexical matches within those candidate messages. They are not deduplicated by question, speaker, or conversation and do not prove that a player asked Sparky for that information.
- No message text, timestamps, player names, or platform identifiers were retained in this note.

## Broad topic signals

| Topic match | Candidate messages |
| --- | ---: |
| Items, robots, and fitting terms | 1,224 |
| Combat and PvP terms | 1,036 |
| Economy and market terms | 1,020 |
| Gathering and resources | 776 |
| Skills and progression | 732 |
| Movement, zones, and world terms | 725 |
| NPCs, loot, and spawns | 548 |
| Lore and factions | 334 |
| Client and connection support | 312 |
| Missions and assignments | 236 |
| Production and crafting | 78 |
| Seasons and objectives | 32 |

Additional focused lexical matches included skills (169), extensions (117), research (86), EP/training/learning (595), outposts (83), SAPs (94), intrusion (12), and terraforming (13). These counts overlap with each other and the table above.

## What this suggests

Many high-signal areas already have structured data or curated coverage: item and robot facts, NPC stats/loot, combat, market mechanics, gathering, movement, missions, lore, and seasons. These counts do not show whether Sparky currently routes or answers them well.

Skills, extensions, and research are the clearest candidate for a new static knowledge source: the logs contain a notable lexical signal, while the current bundle has no dedicated progression explanation. Outpost/SAP mechanics are another uncovered candidate with a smaller signal. Review the corresponding OPWiki pages and verify mechanics against server code before adding either to the bundle.

The old logs span many years, so they are useful for finding topic areas but not for asserting that a rule or answer is still current. Treat them as a discovery aid only. Do not ingest chat text as factual evidence or as model-training data without a separate, reviewed process.

## Coverage follow-up

This analysis predates later Sparky bundle additions. The static progression gap is now addressed by the localized OPWiki Research, Extensions, and Sparks sources. Outpost/SAP mechanics are covered by the localized OPWiki Outposts and Intrusion sources. Topic counts above remain historical lexical signals, not current coverage measurements.
