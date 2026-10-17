# NPC combat behavior

NPC combat behavior depends on the NPC's configured behavior and AI type. There is no single response shared by every NPC. The following describes common server combat patterns; a particular NPC may use a more specialized routine.

## Threats and combat

Combat-capable NPCs track hostile units as threats. Threat can be created by several in-game interactions, including attacks, targeting, and an aggressive NPC noticing a hostile nearby. The server filters targets before combat: a target that is no longer present, is dead, cannot be locked, is invulnerable, is not visible, or otherwise cannot be attacked may be dropped from active threat handling. NPCs use their configured target-selection behavior, so the exact target order can differ.

## Home area

Many mobile NPC combat routines have a configured home position and home range. In the standard aggressor routine, an NPC that leaves this area switches to a homing behavior and moves back toward its home area. When it has no active threats, it also returns home rather than pursuing indefinitely. Stationary NPCs use a different combat path and do not follow the same movement loop.

## Supporting allies

Some NPCs have remote armor repair or energy-transfer equipment. When a suitable friendly ally needs that support, the NPC may pause its regular combat behavior and move into position to support the ally. Support candidates can come from the NPC's group or visible friendly units. NPCs without support equipment do not use this support behavior.

## Do NPCs flee?

The standard NPC flee trigger is currently disabled in the server code. Low armor or core should therefore not be assumed to make a regular NPC flee. Boss NPCs also explicitly do not use that flee trigger. Specialized NPC behaviors may have their own retreat or movement rules, so this does not mean every NPC always stays in place.

These are general behavior rules, not a guarantee about a named NPC. For a specific NPC, use its listed stats, loot, spawn, and other verified facts where available; ask for its name when the question depends on a particular behavior variant.
