# Suggestions and features question-candidate analysis

This is a privacy-reduced planning note from the historical Suggestions and features channel logs. It is not a Sparky knowledge source, an answer-quality evaluation set, or a count of confirmed questions.

## Scope and method

- Read 22 text files from `G:\PerpetuumServer\data\chatlogs\channels\Suggestions and features`, covering 2026-05-21 through 2026-10-11 based on the date directories.
- Parsed 836 chat lines and filtered 9 obvious system notices, joins/leaves, and known announcements.
- The logs contain 755 lines marked with the `<Discord>` speaker tag. Discord author text was removed before analysis. The analysis did not attempt to deduplicate Discord posts against their in-game copies.
- The remaining 827 non-system posts contained 135 broad question candidates: messages containing `?` or beginning with a common question cue. Of those candidates, 129 were marked as Discord posts.
- Topic counts are overlapping lexical matches. This is a feature-discussion channel, so many topic mentions are proposals rather than questions or requests for factual answers.
- No message text, timestamps, player names, or platform identifiers were retained in this note.

## Topic signals

The first table counts lexical matches across all non-system posts. The second counts matches among the question candidates only.

| Topic match | All non-system posts | Question candidates |
| --- | ---: | ---: |
| Items, robots, and fitting | 92 | 19 |
| Combat and PvP | 63 | 13 |
| Seasons and objectives | 62 | 8 |
| Economy and market | 49 | 8 |
| Gathering and resources | 48 | 11 |
| NPCs, loot, and spawns | 46 | 9 |
| Lore and factions | 15 | 4 |
| Movement, zones, and world | 14 | 4 |
| Skills and progression | 13 | 1 |
| Client and connection support | 12 | 1 |
| Production and crafting | 8 | 3 |
| Missions and assignments | 3 | 1 |

## What this suggests

Items/fitting, combat, seasons, economy, gathering, and NPCs are frequent subjects in the channel, but the high all-post counts largely reflect feature proposals and discussion. The question-candidate counts are small and still noisy. Seasons, NPCs/loot, item and robot facts, and gathering already have knowledge coverage in the current bundle; these counts alone do not identify missing facts. Review the actual requested feature topics separately before turning suggestions into mechanics answers or changing game behavior.

Suggestions are not authoritative evidence for current mechanics. Verify any proposed knowledge against server code, the local database copy, or reviewed OPWiki content before adding it to the bundle.
