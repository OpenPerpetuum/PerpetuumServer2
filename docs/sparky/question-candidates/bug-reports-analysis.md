# Bug reports question-candidate analysis

This is a privacy-reduced planning note from the historical Bug reports channel logs. It is not a Sparky knowledge source, an answer-quality evaluation set, or a count of confirmed questions.

## Scope and method

- Read 48 text files from `G:\PerpetuumServer\data\chatlogs\channels\Bug reports`, covering 2025-05-27 through 2026-10-12 based on the date directories.
- Parsed 851 chat lines and filtered 70 obvious system notices, joins/leaves, and known announcements.
- The logs contain 717 lines marked with the `<Discord>` speaker tag. Discord author text was removed before analysis. The analysis did not attempt to deduplicate Discord posts against their in-game copies.
- The remaining 781 non-system posts contained 133 broad question candidates: messages containing `?` or beginning with a common question cue. Of those candidates, 126 were marked as Discord posts.
- Topic counts are overlapping lexical matches. They can include bug descriptions and replies, and do not prove that a player asked Sparky for the information.
- No message text, timestamps, player names, or platform identifiers were retained in this note.

## Topic signals

The first table counts lexical matches across all non-system posts. The second counts matches among the question candidates only.

| Topic match | All non-system posts | Question candidates |
| --- | ---: | ---: |
| Economy and market | 81 | 13 |
| Items, robots, and fitting | 56 | 18 |
| Client and connection support | 32 | 5 |
| Combat and PvP | 30 | 7 |
| NPCs, loot, and spawns | 17 | 4 |
| Skills and progression | 14 | 3 |
| Gathering and resources | 13 | 2 |
| Movement, zones, and world | 15 | 4 |
| Missions and assignments | 3 | 1 |
| Lore and factions | 2 | 0 |
| Production and crafting | 2 | 0 |
| Seasons and objectives | 2 | 2 |

Common issue-word matches (such as error, disconnect, lag, crash, stuck, broken, or missing) occurred in 65 non-system posts. This is a lexical signal, not a validated count of defects.

## What this suggests

Market/economy and items/fitting lead the broad topic matches. Client/connection support and combat also appear often in this bug-report channel. Many entries will be bug reports rather than questions, so treat the all-post table as a topic-discovery aid only. Use the question-candidate table to prioritize possible FAQ coverage, then inspect individual cases through the existing Admin Panel workflow if Sparky’s support for a topic needs evaluation.

Bug reports are not factual evidence for game mechanics. Verify any proposed knowledge against current server code, the local database copy, or reviewed OPWiki content before adding it to the bundle.
