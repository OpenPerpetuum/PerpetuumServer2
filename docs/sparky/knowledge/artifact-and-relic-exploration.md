# Artifact and relic exploration

Perpetuum has two different exploration activities: character-specific artifacts found with a geoscanner, and visible relics that spawn in zones and can be claimed by nearby players. The exact artifact types, relic types, loot, and spawn configuration depend on the current game data.

## Artifact scans

An artifact belongs to a character on a particular zone. Persistent artifacts are generated for that character as needed while scanning, from the artifact types configured for the zone. Some missions also create temporary artifacts for an active target in its target zone.

The artifact scan charge and the fitted geoscanner determine the effective scan range; robot modifiers can affect that range. Scan accuracy affects how precisely the server reports an artifact's estimated position. A scan reports artifacts within range, but a distant result is an estimate rather than an exact location. Move toward the estimate and scan again. When the artifact is close enough, the scan resolves and consumes it, then creates a loot container at its position.

Some artifact types have a configured NPC presence. Resolving one of those artifacts can spawn hostile NPCs and make them target the discovering player, so be prepared for a fight. Artifact loot is selected from a type-specific table using chance and quantity rolls; the table can also require a minimum number of generated drops. A particular item is not guaranteed. Use the structured item-origin facts for the possible loot of a specific artifact type.

## Relic hunting

Relics are visible zone objects marked by beams and are available to nearby players. When a player reaches a relic's interaction range, it is consumed and its loot is delivered in a container; only one player can claim that relic.

Each zone's data configures its relic capacity, respawn interval, and weighted relic types. A relic type may use a configured position or a valid random walkable position. The server adds random variation to the configured interval, so there is no universal relic location or guaranteed global respawn timer. A standard relic can remain for up to three days in the current server implementation; an outpost SAP relic has a maximum lifetime of twelve hours.

Relic loot comes from a type-specific table with chance and quantity rolls. The exact possible items are available through the structured item-origin facts; the presence of an item in that table does not guarantee it in every relic. Current relic positions and availability are live zone state and are not part of this static knowledge source.
